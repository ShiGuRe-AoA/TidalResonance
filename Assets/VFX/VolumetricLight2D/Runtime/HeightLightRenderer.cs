using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Tilemaps;
using Clock = System.Diagnostics.Stopwatch;
using static TidalResonance.VFX.HeightLightSettings;

namespace TidalResonance.VFX
{
    internal sealed partial class HeightLightRenderer : System.IDisposable
    {
        internal interface IGpuSampler
        {
            void Begin(RenderTexture texture, bool soften, bool scatter, bool shafts);
            void Mark(int index);
            void Finish(bool fog);
            void CancelIncomplete();
        }

        internal readonly HeightLightSettings settings;
        internal readonly MapCoverage coverage;
        internal IGpuSampler gpu;
        internal Transform selection;
        internal System.Func<Sprite, string> spriteKey;
        internal Sprite[] buildingSprites;
        internal System.Func<Rect, IFogDensity> densitySource;
        internal float selectionScale = 1;
        internal bool dirty = true, rebake = true, rampDirty = true;
        internal float cloudTravel;

        internal HeightLightRenderer(HeightLightSettings settings, MapCoverage coverage)
        {
            this.settings = settings;
            this.coverage = coverage;
            SetHour(8);
        }

        public void Dispose()
        {
            ClearSurfaceMaps();
            ClearShore();
            ClearField();
            ReleaseSurge();
            ReleaseMovingField();
            VfxResources.Release(weatherMap);
            VfxResources.Release(material);
            VfxResources.Release(normals);
            VfxResources.Release(heights);
            VfxResources.Release(owners);
            VfxResources.Release(surfaces);
            VfxResources.Release(overlay);
            colorVolume.Dispose();
            VfxResources.Release(ramp);
            VfxResources.Release(pointFog);
            VfxResources.Release(grassOffsets);
        }

        private struct Proxy
        {
            public int id;
            public SurfaceOrder order;
            public Bounds bounds;
            public SpriteVolume volume;
            public bool selected, mirror, moving, transformed, flipX, fixture;
            public Renderer source;
            public Sprite sprite;
            public Matrix4x4 matrix;
            public float lift;
            public Transform ground;
        }

        // Renderer2D sorts along world Y. A sorting group uses its root position
        // even when a wall tile or an animation frame extends below that origin.
        internal readonly struct SurfaceOrder : System.IComparable<SurfaceOrder>
        {
            private readonly int layer, order, childLayer, childOrder;
            private readonly float y, childY;

            internal SurfaceOrder(Renderer source, Bounds bounds)
            {
                var group = source.GetComponentInParent<SortingGroup>();
                while (group && !group.sortAtRoot && group.transform.parent)
                {
                    var parent = group.transform.parent.GetComponentInParent<SortingGroup>();
                    if (!parent) break;
                    group = parent;
                }
                bool grouped = group && group.isActiveAndEnabled;
                childLayer = SortingLayer.GetLayerValueFromID(source.sortingLayerID);
                childOrder = source.sortingOrder;
                childY = source is SpriteRenderer sr && sr.spriteSortPoint == SpriteSortPoint.Pivot
                    ? source.transform.position.y : bounds.center.y;
                layer = grouped ? SortingLayer.GetLayerValueFromID(group.sortingLayerID) : childLayer;
                order = grouped ? group.sortingOrder : childOrder;
                y = grouped ? group.transform.position.y : childY;
            }

            public int CompareTo(SurfaceOrder other)
            {
                if (layer != other.layer) return layer.CompareTo(other.layer);
                if (order != other.order) return order.CompareTo(other.order);
                if (y != other.y) return other.y.CompareTo(y);
                if (childLayer != other.childLayer) return childLayer.CompareTo(other.childLayer);
                if (childOrder != other.childOrder) return childOrder.CompareTo(other.childOrder);
                return other.childY.CompareTo(childY);
            }
        }

        private readonly List<Proxy> proxies = new List<Proxy>();
        private readonly Dictionary<(Sprite, LightShape), SpriteVolume> volumes =
            new Dictionary<(Sprite, LightShape), SpriteVolume>();
        // A scene change can trigger a full scan even when all roof art
        // stayed unchanged. Keep at most one scan's automatic fits.
        private Dictionary<Object, SpriteVolume> roofs = new Dictionary<Object, SpriteVolume>();
        private float lastThickness, lastRidge;
        internal Material material;
        internal RenderTexture surfaces, normals;
        private readonly RenderBuffer[] targets = new RenderBuffer[2];
        private readonly Dictionary<SpriteVolume, (Texture2D data, Texture2D normal)> surfaceMaps =
            new Dictionary<SpriteVolume, (Texture2D, Texture2D)>();
        internal RenderTexture overlay;
        internal Rect extent;
        internal int view, width, height;
        internal int ProxyCount => proxies.Count;
        internal const int CloudFlowView = 9;
        internal int cloudLayer;
        internal bool cloudArrows = true;
        // Use the log midpoint for the existing three-tap contrast filter.
        internal float BeamSampleRadius => 1.25f * Mathf.Sqrt(settings.CloudMin * settings.CloudMax);
        internal float ShaftFootSoftness => Mathf.Max(settings.raySoftness, settings.groundRaySoftness);
        internal const float LowerCloudHeight = 8f, FogHeight = 4f;
        internal float CurrentContrast => settings.cycling && settings.followDayContrast ? sky.contrast : settings.contrast;
        private readonly Color[] rampPixels = new Color[LightRamp.Size];
        private Texture2D ramp;
        internal LightShape selectedShape;
        internal float selectionLift;
        internal float ceiling;
        internal Vector4 viewport;
        internal Rect lastBounds;
        internal int skippedMaps;
        internal const string HeightSkipKeyword = "TR_HEIGHT_SKIP";
        private const string AirSkipKeyword = "TR_AIR_SKIP";
        internal float lastDirection, lastElevation;
        internal double scanMs, bakeMs, fieldMs, surfaceMs, uploadMs, submitMs;
        private static readonly ProfilerMarker ScanMarker = new ProfilerMarker("HeightLight.Scan");
        private static readonly ProfilerMarker MotionMarker = new ProfilerMarker("HeightLight.TrackMotion");
        private static readonly ProfilerMarker StaticMarker = new ProfilerMarker("HeightLight.StaticField");
        private static readonly ProfilerMarker MovingMarker = new ProfilerMarker("HeightLight.MovingField");
        private static readonly ProfilerMarker SurfacesMarker = new ProfilerMarker("HeightLight.Surfaces");
        private static readonly ProfilerMarker UploadMarker = new ProfilerMarker("HeightLight.BuildSurfaceMap");
        private static readonly ProfilerMarker OverlayMarker = new ProfilerMarker("HeightLight.Overlay");
        private static double Elapsed(long start) => (Clock.GetTimestamp() - start) * 1000d / Clock.Frequency;

        internal Texture2D GetRamp()
        {
            if (ramp && !rampDirty) return ramp;
            LightRamp.Build(rampPixels, settings.shadowColor, settings.lightColor, settings.gradientBlend, settings.low, settings.high, settings.transition);
            if (!ramp) ramp = DataTexture(LightRamp.Size, 1);
            ramp.SetPixels(rampPixels);
            ramp.Apply(false, false);
            rampDirty = false;
            return ramp;
        }

        internal static LightShape Classify(Renderer renderer, string spriteKey)
        {
            var manual = renderer ? renderer.GetComponentInParent<HeightShapeOverride>() : null;
            if (manual && manual.enabled && manual.shape != LightShape.Auto) return manual.shape;
            if (renderer is SpriteRenderer sprite)
            {
                var assigned = HeightShapeLibrary.Lookup(sprite.sprite);
                if (assigned != LightShape.Auto) return assigned;
            }
            if (renderer is TilemapRenderer)
            {
                string n = renderer.name;
                if (n.StartsWith("Building") || n == "Hospital" || n == "NoodleStore" ||
                    n == "CapsHouse" || n == "Wine" || n == "Seller") return LightShape.Roof;
                return LightShape.Ignore;
            }

            for (Transform t = renderer ? renderer.transform : null; t != null; t = t.parent)
            {
                string n = t.name;
                if (n == "Shadow" || n.Contains("Shadow")) return LightShape.Ignore;
                if (n == "Trees") break;
                if (n.StartsWith("Tree") || n.StartsWith("树木")) return LightShape.Tree;
                if (n.StartsWith("Stall")) return LightShape.Roof;
                if (n.StartsWith("Shrub") || n.StartsWith("Rock") || n.StartsWith("Stone")) return LightShape.Rock;
                if (n.StartsWith("PC_") || n.StartsWith("Player") || n.StartsWith("NPC")) return LightShape.Upright;
            }
            return LightStructure.IsDemoBuilding(spriteKey) ? LightShape.Roof : LightShape.Ignore;
        }

#if UNITY_EDITOR
        private bool ignoreRoofCache;
        internal int RoofCacheHits { get; private set; }
        internal IEnumerable<SpriteVolume> ScanUncachedRoofs()
        {
            ignoreRoofCache = true;
            material = new Material(coverage.shader) { hideFlags = HideFlags.HideAndDontSave };
            RefreshPointFixtures();
            Scan();
            var seen = new HashSet<SpriteVolume>();
            foreach (var p in proxies)
                if (p.volume.Shape == LightShape.Roof && seen.Add(p.volume)) yield return p.volume;
        }
#endif

        private SpriteVolume CreateVolume(RoofSilhouette image, LightShape shape)
        {
            bool useCache = shape == LightShape.Roof;
#if UNITY_EDITOR
            useCache &= !ignoreRoofCache;
#endif
            var cached = useCache ? RoofCache.TryLoad(image, settings.thickness, settings.ridge) : null;
#if UNITY_EDITOR
            if (cached != null) RoofCacheHits++;
#endif
            return cached ?? new SpriteVolume(image, shape, settings.thickness, settings.ridge);
        }

        private void Register(Renderer renderer, Dictionary<Object, SpriteVolume> previous)
        {
            if (coverage.Excluded(renderer) || !renderer.gameObject.activeInHierarchy) return;
            bool selected = selection && renderer.transform.IsChildOf(selection);
            var requested = selected ? selectedShape : LightShape.Auto;
            if (requested == LightShape.Ignore) return;
            var sr = renderer as SpriteRenderer;
            if (sr && (!sr.sprite || sr.color.a < .2f || sr.drawMode != SpriteDrawMode.Simple)) return;
            string key = sr ? spriteKey?.Invoke(sr.sprite) : null;
            bool fixture = sr && fixtures.ContainsKey(renderer);
            var manual = renderer.GetComponentInParent<HeightShapeOverride>();
            bool specified = manual && manual.enabled && manual.shape != LightShape.Auto;
            var shape = requested != LightShape.Auto ? requested :
                specified ? manual.shape : fixture ? LightShape.Fixture : Classify(renderer, key);
            if (!specified && shape == LightShape.Ignore && sr && buildingSprites != null &&
                HeightShapeLibrary.Lookup(sr.sprite) == LightShape.Auto &&
                System.Array.IndexOf(buildingSprites, sr.sprite) >= 0) shape = LightShape.Roof;
            var map = sr ? null : renderer.GetComponent<Tilemap>();
            if (shape == LightShape.Ignore)
            {
                if (map && !specified) RegisterCells(renderer, map);
                return;
            }
            var ground = sr ? GroundAnchor(sr) : null;
            var b = renderer.bounds;
            bool mirror = false, transformed = false;
            if (map)
            {
                var size = map.cellBounds.size;
                if ((long)size.x * size.y * size.z > 100000) { skippedMaps++; return; }
                if (!RoofSilhouette.MapBounds(map, out b)) return;
            }
            else
            {
                var matrix = sr.localToWorldMatrix;
                transformed = Mathf.Abs(matrix.m01) > .00001f || Mathf.Abs(matrix.m10) > .00001f ||
                    (sr.flipY ^ (matrix.m11 < 0));
                mirror = !transformed && (sr.flipX ^ (matrix.m00 < 0));
            }
            if (b.size.x < .0001f || b.size.y < .0001f) return;
            SpriteVolume volume;
            if (!sr || transformed || !volumes.TryGetValue((sr.sprite, shape), out volume))
            {
                // A rotated or upside-down instance needs its own world
                // silhouette. A source-space eave is no longer horizontal.
                var image = transformed ? RoofSilhouette.Capture(null, b, material, sr.sprite, sr)
                    : sr ? RoofSilhouette.Capture(null, sr.sprite.bounds, material, sr.sprite)
                    : RoofSilhouette.Capture(map, b, material);
                if (image == null) return;
                Object source = sr && !transformed ? (Object)sr.sprite : renderer;
                bool autoRoof = shape == LightShape.Roof;
                if (!autoRoof || !previous.TryGetValue(source, out volume) || !SameImage(image, volume.Image))
                    volume = CreateVolume(image, shape);
                if (autoRoof) roofs[source] = volume;
                if (sr && !transformed) volumes[(sr.sprite, shape)] = volume;
            }
            if (sr)
            {
                tracked.Add(sr);
                shoreVolumes[sr] = volume;
            }
            else if (map && shape == LightShape.Roof)
                shores.Add(new WaterEdge(renderer, b, volume, false));
            proxies.Add(new Proxy
            {
                id = proxies.Count + 1, fixture = fixture, bounds = b, volume = volume, mirror = mirror, selected = selected,
                order = new SurfaceOrder(renderer, b),
                source = renderer, sprite = sr ? sr.sprite : null, matrix = renderer.localToWorldMatrix,
                transformed = transformed, flipX = sr && sr.flipX, ground = ground,
                lift = ground ? Mathf.Max(0, volume.GroundY(b) - ground.position.y) : selected ? selectionLift : 0,
                moving = ground || shape == LightShape.Fixture || shape == LightShape.Upright || (selected && selectionLift > 0) ||
                         (sr && sr.GetComponentInParent<Rigidbody2D>())
            });
        }

        internal static Transform GroundAnchor(SpriteRenderer sr)
        {
            var manual = sr.GetComponentInParent<HeightShapeOverride>();
            if (manual && manual.enabled && manual.ground) return manual.ground;
            var ema = sr.GetComponentInParent<FallenEma>();
            return ema ? ema.transform : null;
        }

        // A mixed map has no single ground line. Cache one silhouette per tile art
        // and position only explicitly assigned cells in the static field.
        private void RegisterCells(Renderer renderer, Tilemap map)
        {
            var cells = map.cellBounds;
            if (!HeightShapeLibrary.ContainsTiles(map)) return;
            if ((long)cells.size.x * cells.size.y * cells.size.z > 100000) { skippedMaps++; return; }
            var matrix = renderer.localToWorldMatrix;
            foreach (var cell in cells.allPositionsWithin)
            {
                var sprite = map.GetSprite(cell);
                var shape = HeightShapeLibrary.Lookup(sprite, true);
                if (shape == LightShape.Auto || shape == LightShape.Ignore || map.color.a * map.GetColor(cell).a < .2f) continue;
                var basis = RoofSilhouette.CellMatrix(map, cell);
                var bounds = sprite.bounds;
                var center = basis.MultiplyPoint3x4(bounds.center);
                var x = basis.MultiplyVector(Vector3.right * bounds.size.x);
                var y = basis.MultiplyVector(Vector3.up * bounds.size.y);
                var size = new Vector3(Mathf.Abs(x.x) + Mathf.Abs(y.x), Mathf.Abs(x.y) + Mathf.Abs(y.y), 0);
                if (size.x < .0001f || size.y < .0001f) continue;
                var b = new Bounds(center, size);
                bool rotated = Mathf.Abs(x.y) + Mathf.Abs(y.x) > .00001f || y.y < 0;
                if (!volumes.TryGetValue((sprite, shape), out var volume) || rotated)
                {
                    var image = rotated ? RoofSilhouette.Capture(null, b, material, sprite, cellMatrix: basis)
                                        : RoofSilhouette.Capture(null, bounds, material, sprite);
                    if (image == null) continue;
                    volume = CreateVolume(image, shape);
                    if (!rotated) volumes[(sprite, shape)] = volume;
                }
                if (shape == LightShape.Deck)
                {
                    var deck = new WaterEdge(renderer, b, volume, !rotated && x.x < 0);
                    decks.Add(deck);
                    // Only the exposed south edge can reflect. Internal seams
                    // would otherwise repeat the whole deck beneath each row.
                    if (HeightShapeLibrary.Lookup(map.GetSprite(cell + Vector3Int.down), true) != LightShape.Deck)
                        shores.Add(deck);
                }
                proxies.Add(new Proxy { id = proxies.Count + 1, bounds = b, volume = volume,
                    order = new SurfaceOrder(renderer, b),
                    sprite = sprite, source = renderer, matrix = matrix, mirror = !rotated && x.x < 0 });
            }
        }

        private static bool SameImage(RoofSilhouette a, RoofSilhouette b)
        {
            if (a.W != b.W || a.H != b.H) return false;
            for (int i = 0; i < a.Pixels.Length; i++)
            {
                var p = a.Pixels[i];
                var q = b.Pixels[i];
                if (p.r != q.r || p.g != q.g || p.b != q.b || p.a != q.a) return false;
            }
            return true;
        }

        internal void Scan()
        {
            long started = Clock.GetTimestamp();
            ClearSurfaceMaps();
            ClearShore();
            ClearField();
            tracked.Clear();
            proxies.Clear();
            volumes.Clear();
            var previous = roofs;
            roofs = new Dictionary<Object, SpriteVolume>();
            if (lastThickness != settings.thickness || lastRidge != settings.ridge) previous.Clear();
            lastThickness = settings.thickness;
            lastRidge = settings.ridge;
            skippedMaps = 0;
            foreach (var map in Object.FindObjectsByType<TilemapRenderer>(FindObjectsSortMode.None)) Register(map, previous);
            foreach (var sprite in Object.FindObjectsByType<SpriteRenderer>(FindObjectsSortMode.None)) Register(sprite, previous);
            SortProxies();
            scanMs = Elapsed(started);
        }

        private void SortProxies()
        {
            proxies.Sort((a, b) =>
            {
                int result = a.order.CompareTo(b.order);
                return result != 0 ? result : a.id.CompareTo(b.id);
            });
            for (int i = 0; i < proxies.Count; i++)
                if (proxies[i].fixture) fixtures[proxies[i].source] = i;
        }

        // World Y increases north, source rows increase south. Keep the
        // projected surface and ground field on their own sampling grids.
        private static void Rasterize(Proxy obj, Rect region, int nx, int ny, float gain, Color[] field, Vector2[] casterIds)
        {
            var volume = obj.volume;
            var a = volume.Image;
            var b = obj.bounds;
            float sx = b.size.x / a.W, sy = b.size.y / a.H;
            float dx = region.width / nx, dy = region.height / ny;
            float origin = volume.GroundY(b) - obj.lift;
            float pixelHeight = sy * gain;
            float shell = Mathf.Max(pixelHeight, dy);
            bool preserveGaps = volume.Shape == LightShape.Upright ||
                                volume.Shape == LightShape.Fixture || volume.Shape == LightShape.Openwork;
            int left = Mathf.Max(0, Mathf.FloorToInt((b.min.x - region.x) / dx));
            int right = Mathf.Min(nx, Mathf.CeilToInt((b.max.x - region.x) / dx));
            for (int x = left; x < right; x++)
            {
                int col = Mathf.FloorToInt((region.x + (x + .5f) * dx - b.min.x) / sx);
                if ((uint)col >= a.W) continue;
                if (obj.mirror) col = a.W - 1 - col;
                var limits = volume.CasterLimits;
                // Only the part of a column behind the wall foot can reach
                // the ground. A projecting eave still casts as a thin shell.
                int groundStart = 0;
                if (volume.ContactRows != null)
                {
                    int foot = volume.ContactRows[col];
                    if (foot < 0) groundStart = ny;
                    else if (limits != null)
                        groundStart = Mathf.FloorToInt((origin - (foot - volume.Root) * sy - region.y) / dy);
                }
                // Project each occupied interval into the horizontal ground
                // field. Keep empty space beneath foliage and respect owner
                // IDs for cross-object shadows without self-occlusion.
                for (int row = a.First[col]; row <= a.Last[col]; row++)
                {
                    int j = row * a.W + col;
                    if (!a.Has(j)) continue;
                    ref readonly var s = ref volume.Data[j];
                    int start = Mathf.FloorToInt((origin - s.front * sy - region.y) / dy);
                    if (start >= ny) continue;
                    int end = Mathf.FloorToInt((origin - s.back * sy - region.y) / dy);
                    if (end < 0) continue;
                    if (start < 0) start = 0;
                    if (end >= ny) end = ny - 1;
                    float height = limits == null ? s.z : limits[col].Height(s);
                    bool leaves = volume.IsFoliage(j);
                    // The visible trunk ends at the silhouette split, but its
                    // shadow caster continues inside the crown. Extend only
                    // the grounded top section, never the hanging leaves.
                    if (row == a.Crown + 1 && volume.Shape == LightShape.Tree && !leaves)
                        height = Mathf.Lerp(height, volume.Peak, .25f);
                    float z = height * sy * gain + obj.lift;
                    // Roof halves use signed IDs. A filled facade belongs
                    // to both halves. The RGFloat owner map stores its half
                    // step exactly without changing the ground height.
                    float solidId = obj.id;
                    if (volume.Transverse != null)
                    {
                        if (limits != null && s.normal.z == 0) solidId += .5f;
                        else if (volume.Transverse[j]) solidId = -solidId;
                    }
                    if (preserveGaps)
                    {
                        // Rounded characters add front depth to z. Start at the
                        // source row so only the actual sole reaches the ground.
                        float baseZ = obj.lift + Mathf.Max(0, volume.Root - row - .5f) * pixelHeight;
                        for (int y = start; y <= end; y++)
                        {
                            int i = x + y * nx;
                            SpriteVolume.AddFixtureSample(ref field[i], ref casterIds[i], obj.id,
                                baseZ, z + .5f * pixelHeight, pixelHeight);
                        }
                        continue;
                    }
                    float underside = Mathf.Max(obj.lift, z - (leaves ? pixelHeight : shell));
                    for (int y = start; y <= end; y++)
                    {
                        float low = leaves || y < groundStart ? underside : obj.lift;
                        int i = x + y * nx;
                        if (leaves)
                        {
                            if (casterIds[i].y != obj.id)
                            {
                                if (field[i].b >= z) continue;
                                casterIds[i].y = obj.id;
                                field[i].g = field[i].b = z;
                            }
                            if (low < field[i].g) field[i].g = low;
                            if (z > field[i].b) field[i].b = z;
                        }
                        else if (z > 0)
                        {
                            // R/A store the upper/lower solid elevations. G/B
                            // remain independent so foliage can overlap a roof.
                            if (field[i].r == 0 || low < field[i].a) field[i].a = low;
                            if (z <= field[i].r) continue;
                            field[i].r = z;
                            casterIds[i].x = solidId;
                        }
                    }
                }
            }
        }

        private static Texture2D DataTexture(int w, int h, TextureFormat format = TextureFormat.RGBAHalf)
        {
            return new Texture2D(w, h, format, false, true)
            {
                hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
        }

        private SpriteVolume preparing;
        private Task<(Color[] pixels, Color[] vectors)> preparation;

        private void ClearSurfaceMaps()
        {
            // Workers only hold managed source data. Never publish a result
            // belonging to a previous scan into the current texture cache.
            preparing = null;
            preparation = null;
            foreach (var pair in surfaceMaps.Values)
            {
                VfxResources.Release(pair.data);
                VfxResources.Release(pair.normal);
            }
            surfaceMaps.Clear();
        }

        private static float ViewGap(Rect visible, Bounds b)
        {
            float dx = Mathf.Max(b.min.x - visible.xMax, visible.xMin - b.max.x);
            float dy = Mathf.Max(b.min.y - visible.yMax, visible.yMin - b.max.y);
            return Mathf.Max(dx, dy);
        }

        private void PrepareNearbySurface(Rect visible)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            if (preparation != null)
            {
                if (!preparation.IsCompleted) return;
                SurfaceMap(preparing);
            }
            // During the zoom, dense tree crowns can cost as much as a roof.
            // Prepare one surface at a time, nearest first. Upload on the main thread.
            SpriteVolume closest = null;
            float distance = Mathf.Max(visible.height * .5f, surgeZoom.far * 2);
            foreach (var obj in proxies)
            {
                var volume = obj.volume;
                if (obj.moving || (volume.Shape != LightShape.Roof &&
                    !(surgeZoom.far > 0 && volume.Shape == LightShape.Tree))) continue;
                if (surfaceMaps.ContainsKey(volume)) continue;
                float gap = ViewGap(visible, obj.bounds);
                if (gap < 0 || gap >= distance) continue;
                closest = volume;
                distance = gap;
            }
            if (closest == null) return;
            StartPreparation(closest);
#endif
        }

        private void StartPreparation(SpriteVolume volume)
        {
            preparing = volume;
            // Initialize the project colour lookup on the main thread.
            LightRamp.Luminance(default);
            var bytes = RoofCache.LoadSurface(volume);
            preparation = Task.Run(() => RoofCache.DecodeSurface(volume, bytes));
        }

        internal static (Color[] pixels, Color[] vectors) SurfacePixels(SpriteVolume volume)
        {
            var image = volume.Image;
            var pixels = new Color[volume.Data.Length];
            var vectors = new Color[pixels.Length];
            var slopes = volume.BuildingSlopes();
            bool building = volume.CasterLimits != null;
            // Track a continuous facade between two storeys. A lower
            // awning must not inherit the solid fill beneath a dormer.
            int wallGap = Mathf.Max(3, Mathf.CeilToInt(image.Span * .07f));
            int[] wallRows = building ? new int[image.W] : null;
            if (building) System.Array.Fill(wallRows, -1);
            for (int i = 0; i < pixels.Length; i++)
            {
                if (!image.Has(i))
                {
                    if (building) wallRows[i % image.W] = -1;
                    continue;
                }
                var sample = volume.Data[i];
                Vector3 n = sample.normal;
                int surface = 0;
                if (building)
                {
                    // -1 before the first roof, -2 below a storey break.
                    ref int rows = ref wallRows[i % image.W];
                    if (n.z == 0)
                    {
                        surface = 1;
                        if (rows >= 0) rows++;
                    }
                    else
                    {
                        rows = rows == -2 || rows >= wallGap ? -2 : 0;
                        surface = rows == -2 ? 2 : 3;
                    }
                }
                // RGBAFloat: two units per surface class leave [0,1] for
                // luminance. Alpha magnitude stores relief, sign the roof body.
                Vector2 slope = slopes == null ? Vector2.zero : slopes[i];
                float sign = volume.Transverse != null && volume.Transverse[i] ? -1 : 1;
                float light = surface * 2 + LightRamp.Luminance(image.Pixels[i]);
                pixels[i] = new Color(sample.z, sample.front, light, sign * (1 + slope.x));
                vectors[i] = new Color(n.x, n.y, n.z, slope.y);
            }
            return (pixels, vectors);
        }

        // Upload once per distinct volume. Instances apply their own transform.
        private (Texture2D data, Texture2D normal) SurfaceMap(SpriteVolume volume)
        {
            if (surfaceMaps.TryGetValue(volume, out var pair)) return pair;
            using var sampleScope = UploadMarker.Auto();
            long start = Clock.GetTimestamp();
            var pending = volume == preparing ? preparation : null;
            if (pending != null)
            {
                preparing = null;
                preparation = null;
            }
            var (pixels, vectors) = pending != null ? pending.GetAwaiter().GetResult() :
                RoofCache.DecodeSurface(volume, RoofCache.LoadSurface(volume));
            var image = volume.Image;
            var data = DataTexture(image.W, image.H, TextureFormat.RGBAFloat);
            var normal = DataTexture(image.W, image.H);
            data.SetPixelData(pixels, 0);
            data.Apply(false, true);
            normal.SetPixels(vectors);
            normal.Apply(false, true);
            uploadMs += Elapsed(start);
            return surfaceMaps[volume] = (data, normal);
        }

        internal void DrawSurfaces(Rect visible, int rw, int rh)
        {
            PrepareNearbySurface(visible);
            var format = proxies.Count <= 2048 ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGBFloat;
            if (!surfaces || surfaces.width != rw || surfaces.height != rh || surfaces.format != format ||
                !surfaces.IsCreated() || !normals || !normals.IsCreated())
            {
                VfxResources.Release(surfaces);
                VfxResources.Release(normals);
                surfaces = Target(rw, rh, format);
                normals = Target(rw, rh, RenderTextureFormat.ARGB32);
            }
            var old = RenderTexture.active;
            try
            {
                targets[0] = surfaces.colorBuffer;
                targets[1] = normals.colorBuffer;
                Graphics.SetRenderTarget(targets, surfaces.depthBuffer);
                GL.Clear(false, true, Color.clear);
                material.SetVector("_PixelStep", new Vector4(visible.width / rw, visible.height / rh, 0, 0));
                material.SetFloat("_BuildingDetail", settings.buildingDetail);
                material.SetVector("_Visible", new Vector4(visible.x, visible.y, visible.width, visible.height));
                foreach (var obj in proxies)
                {
                    Bounds b = obj.bounds;
                    bool draw = visible.Overlaps(new Rect(b.min.x, b.min.y, b.size.x, b.size.y));
                    if (!draw) continue;
                    var v = obj.volume;
                    float gain = Gain(obj);
                    float sx = b.size.x / v.Image.W, sy = b.size.y / v.Image.H;
                    var maps = SurfaceMap(v);
                    material.SetTexture("_LocalData", maps.data);
                    material.SetTexture("_LocalNormal", maps.normal);
                    material.SetVector("_WorldRect", new Vector4(b.min.x, b.min.y, b.size.x, b.size.y));
                    material.SetVector("_Scale", new Vector4(sy, (obj.mirror ? -1 : 1) * sy / sx, gain, obj.id));
                    material.SetFloat("_RootY", v.GroundY(b) - obj.lift);
                    material.SetFloat("_Lift", obj.lift);
                    material.SetPass(6);
                    Graphics.DrawProceduralNow(MeshTopology.Triangles, 6);
                }
            }
            finally { RenderTexture.active = old; }
        }

        internal static Rect VisibleBounds(Camera cam)
        {
            float h = cam.orthographicSize * 2;
            Vector2 size = new Vector2(h * cam.aspect, h);
            return new Rect((Vector2)cam.transform.position - size * .5f, size);
        }

        private void Bake(Rect visible, int rw, int rh)
        {
            long started = Clock.GetTimestamp();
            fieldMs = surfaceMs = uploadMs = 0;
            using (StaticMarker.Auto()) UpdateField(visible);
            using (MovingMarker.Auto()) UpdateMovingField();
            fieldMs = Elapsed(started) - uploadMs;
            long mark = Clock.GetTimestamp();
            double before = uploadMs;
            using (SurfacesMarker.Auto()) DrawSurfaces(visible, rw, rh);
            surfaceMs = Elapsed(mark) - (uploadMs - before);
            bakeMs = Elapsed(started);
        }

        internal bool Render(Rect visible, int pixelWidth, int pixelHeight, Material surge = null)
        {
            if (visible.width <= 0 || visible.height <= 0 || pixelWidth <= 0 || pixelHeight <= 0) return false;
            if (!material)
            {
                var shader = coverage.shader;
                if (!shader || !shader.isSupported) return false;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            sceneWidth = pixelWidth;
            sceneHeight = pixelHeight;
            float resolution = Mathf.Min(1f, 1536f / Mathf.Max(pixelWidth, pixelHeight));
            int rw = Mathf.Max(1, Mathf.RoundToInt(pixelWidth * resolution));
            int rh = Mathf.Max(1, Mathf.RoundToInt(pixelHeight * resolution));
            if (!overlay || overlay.width != rw || overlay.height != rh)
            {
                VfxResources.Release(overlay);
                overlay = new RenderTexture(rw, rh, 0, RenderTextureFormat.ARGB32)
                    { hideFlags = HideFlags.HideAndDontSave };
            }
            if (view == CloudFlowView)
            {
                BindClouds(visible, 0, 0);
                material.SetVector("_FlowDisplay", new Vector4(rw, rh, cloudLayer, cloudArrows ? settings.cloudSpeed : 0));
                var previous = RenderTexture.active;
                try { Graphics.Blit(Texture2D.blackTexture, overlay, material, 11); }
                finally { RenderTexture.active = previous; }
                return true;
            }
            RefreshPointFixtures();
            if (!dirty)
                using (MotionMarker.Auto()) TrackMotion();
            if (dirty)
                using (ScanMarker.Auto()) Scan();
            // Resolve the emitter against this frame's sprite and bounds.
            CollectPoints(visible);
            if (dirty || rebake || !surfaces || surfaces.width != rw || surfaces.height != rh ||
                !surfaces.IsCreated() || !normals.IsCreated() || !heights.IsCreated() || !owners.IsCreated() ||
                lastDirection != CurrentDirection || lastElevation != CurrentElevation ||
                lastBounds != visible)
            {
                Bake(visible, rw, rh);
                lastDirection = CurrentDirection;
                lastElevation = CurrentElevation;
                lastBounds = visible;
                dirty = rebake = false;
            }
            else if (surgeZoom.far > 0) PrepareNearbySurface(visible);
            if (surgeZoom.far > 0 || stagedSpan > 0) WarmSurge(visible);
            material.SetTexture("_Receivers", surfaces);
            material.SetTexture("_Owners", owners);
            material.SetTexture("_Normals", normals);
            material.SetVector("_Viewport", viewport);
            material.SetVector("_Field", new Vector4(1 / extent.width, 1 / extent.height, ceiling, extent.width / width));
            long submit = Clock.GetTimestamp();
            using (OverlayMarker.Auto())
            {
                BindWeatherMap(visible, (rw + 1) / 2, (rh + 1) / 2);
                if (surge)
                {
                    BindSurge(surge);
                    surge.SetVector("_Visible", new Vector4(visible.x, visible.y, visible.width, visible.height));
                    BuildSurge(surge, pixelWidth, pixelHeight);
                }
                else ReleaseSurge();
                RenderOverlay(overlay, visible);
            }
            submitMs = Elapsed(submit);
            return true;
        }

        private int sceneWidth, sceneHeight;
        internal readonly SceneColorVolume colorVolume = new SceneColorVolume();

        internal bool BindColorVolume()
        {
            if (!settings.cycling || settings.colorVolumeStrength <= 0 || view != 0) return false;
            int index = DayInterval(hour, out float t, out _);
            return colorVolume.Bind(material, settings.dayKeys, index, t, settings.colorVolumeStrength);
        }

        internal void Composite(CommandBuffer cmd, RenderTargetIdentifier target)
        {
            bool grade = BindColorVolume();
            // Grading needs the original pixel grid. Share this copy with point lights.
            if (points.Count > 0 || grade)
            {
                cmd.GetTemporaryRT(PointSource, grade ? sceneWidth : overlay.width, grade ? sceneHeight : overlay.height,
                    0, FilterMode.Point, RenderTextureFormat.DefaultHDR);
                cmd.Blit(target, PointSource);
            }
            float exposure = DayExposure;
            material.SetFloat("_DayExposure", exposure);
            if (grade)
            {
                material.SetTexture("_GradeOverlay", overlay);
                cmd.Blit(PointSource, target, material, 20);
            }
            else
            {
                if (settings.weather.enabled || CurrentSkyTint.a > 0 || exposure != 1)
                    cmd.Blit(Texture2D.whiteTexture, target, material, 7);
                cmd.Blit(overlay, target, material, 8);
            }
            if (points.Count > 0) DrawPoints(cmd, target);
            else if (grade) cmd.ReleaseTemporaryRT(PointSource);
        }

        internal void BindClouds(Rect bounds, float sunlight, float shafts)
        {
            material.SetVector("_RayBounds", new Vector4(bounds.x, bounds.y, bounds.width, bounds.height));
            material.SetVector("_RayCloud", new Vector4(settings.cloudCover, cloudTravel, sunlight, shafts));
            float ratio = settings.CloudMax / settings.CloudMin;
            // Fade from the original 2.37 octave to the fine endpoint as the range opens.
            float variation = Mathf.Clamp01((ratio - 1) / 1.37f);
            material.SetVector("_CloudScale", new Vector4(settings.CloudMax, BeamSampleRadius, variation,
                Mathf.Lerp(2.37f, ratio, variation)));
            material.SetFloat("_CloudDetailFrequency", 5.13f * Mathf.Sqrt(ratio));
            material.SetFloat("_RaySoftness", settings.raySoftness);
            material.SetFloat("_ShaftFootSoftness", ShaftFootSoftness);
        }

        internal static RenderTexture HeightLevel(int w, int h)
        {
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear);
            rt.filterMode = FilterMode.Point;
            rt.wrapMode = TextureWrapMode.Clamp;
            return rt;
        }

        private void RenderOverlay(RenderTexture target, Rect bounds)
        {
            if (view == 0 || view == 2 || view == 7)
            {
                coverage.Bind(material, bounds);
                BindGrass(coverage.HasGrass);
            }
            else material.SetVector("_GrassParams", Vector4.zero);
            float a = CurrentDirection * Mathf.Deg2Rad;
            float slope = Mathf.Tan(Mathf.Min(CurrentElevation, 89.99f) * Mathf.Deg2Rad);
            Vector2 sunDirection = new Vector2(Mathf.Sin(a), Mathf.Cos(a));
            Vector2 sunSlope = sunDirection / slope;
            material.SetVector("_Sun", new Vector4(sunDirection.x, sunDirection.y, slope, CurrentElevation / 90));
            material.SetFloat("_Moving", movingVisible ? 1 : 0);
            if (movingVisible)
            {
                material.SetTexture("_MovingHeight", movingHeight);
                material.SetTexture("_MovingOwner", movingOwner);
            }
            Sky cloudy = CloudySky();
            BindOvercast(cloudy);
            float maxSoftness = settings.weather.enabled ? Mathf.Max(settings.softness, settings.weather.softness) : settings.softness;
            bool soften = maxSoftness > 0 && (view == 0 || view == 2 || view == 7);
            float density = CurrentDensity;
            float direct = settings.cycling ? sky.direct : 1;
            float sunlight = settings.cloudRays ? (1 - MoonWeight) * direct : 0;
            bool litView = view == 0 || view == 3;
            bool solar = sunlight > 0 && settings.cloudCover < 1 && (litView || view == 2 || view == 7);
            float shaftStrength = solar && litView ? settings.rayStrength * ShaftVisibility : 0;
            bool shafts = shaftStrength > 0;
            bool scatter = litView && (density > 0 || (settings.weather.enabled && cloudy.density > 0));
            BindClouds(bounds, sunlight, shaftStrength);
            // Both wind fields meet at the low cloud plane. Only manual lighting
            // uses sun parallax between layers, so the day orbit can't move the source.
            Vector2 layerSlope = settings.cycling ? Vector2.zero : sunSlope;
            Vector2 shaftSlope = settings.cycling ? DayShaftSlope : sunSlope;
            material.SetVector("_CloudProjection", new Vector4(layerSlope.x, layerSlope.y, shaftSlope.x, shaftSlope.y));
            material.SetFloat("_RayFogGain", settings.fogBoost);
            material.SetFloat("_RayClear", settings.clearScatter);
            material.SetVector("_LayerHeights", new Vector4(LowerCloudHeight, FogHeight, 0, 0));
            material.SetVector("_Control", new Vector4(settings.strength * direct, scatter ? density : 0, view, soften ? maxSoftness : 0));
            // The composite already applies contact strength to the lighting ramp.
            material.SetVector("_ShadowStrength", new Vector4(settings.strength,
                settings.strength > 0 ? Mathf.Clamp01(settings.farStrength / settings.strength) : 0, 0, 0));
            material.SetVector("_AirColor", AirColor);
            if (view == 0)
            {
                material.SetVector("_Fill", new Vector4(settings.ambient, settings.skyFill, 0, 0));
                bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
                material.SetVector("_ShadowTint", linear ? settings.shadowColor.linear : settings.shadowColor);
                Color globalTint = linear ? settings.globalColor.linear : settings.globalColor;
                globalTint.a = Mathf.Clamp(settings.globalStrength, 0, MaxGlobalStrength);
                material.SetVector("_GlobalTint", globalTint);
                material.SetVector("_AmbientGain", AmbientGain(CurrentSkyTint));
                material.SetVector("_RampParams", new Vector4(settings.lightTint * direct, settings.preserveInk ? 1 : 0,
                    CurrentContrast * direct, 0));
                material.SetTexture("_LightRamp", GetRamp());
            }
            // Keep receiver IDs exact in both filters, including large scenes.
            var format = surfaces.format == RenderTextureFormat.ARGBFloat
                ? RenderTextureFormat.ARGBFloat : RenderTextureFormat.ARGBHalf;
            bool halfAir = scatter && (settings.quality == 2 || (settings.quality == 1 && target.width * target.height >= 900000));
            int aw = halfAir ? (target.width + 1) / 2 : target.width;
            int ah = halfAir ? (target.height + 1) / 2 : target.height;
            material.SetVector("_AirSize", halfAir ? new Vector4(aw, ah, 1f / aw, 1f / ah) : Vector4.zero);
            RenderTexture Buffer(int w, int h)
            {
                var rt = RenderTexture.GetTemporary(w, h, 0, format, RenderTextureReadWrite.Linear);
                rt.filterMode = FilterMode.Point;
                rt.wrapMode = TextureWrapMode.Clamp;
                return rt;
            }
            var old = RenderTexture.active;
            RenderTexture mask = null, air = null, temp = null, localFog = null, shaftLight = null, openings = null;
            RenderTexture filteredOpenings = null;
            RenderTexture level4 = null, level16 = null;
            void Filter(RenderTexture source, int pass)
            {
                material.SetVector("_BlurAxis", new Vector4(1f / source.width, 0, 0, 0));
                Graphics.Blit(source, temp, material, pass);
                material.SetVector("_BlurAxis", new Vector4(0, 1f / source.height, 0, 0));
                Graphics.Blit(temp, source, material, pass);
            }
            try
            {
                gpu?.Begin(target, soften, scatter, shafts);
                // Field tiles are 64 texels wide. Both reductions cover whole blocks,
                // including any moving casters, without padding or temporal caching.
                bool skipAir = settings.hierarchicalShadows && settings.hierarchicalAir && scatter;
                if (settings.hierarchicalShadows && (view == 0 || view == 2 || view == 7 || skipAir))
                {
                    level4 = HeightLevel(width / 4, height / 4);
                    level16 = HeightLevel(width / 16, height / 16);
                    int reduce = material.FindPass("ReduceHeight");
                    material.SetFloat("_ReduceCasters", 1);
                    Graphics.Blit(heights, level4, material, reduce);
                    material.SetFloat("_ReduceCasters", 0);
                    Graphics.Blit(level4, level16, material, reduce);
                    material.SetVector("_GridSize", new Vector4(width, height, 1f / width, 1f / height));
                    material.SetTexture("_Top4", level4);
                    material.SetTexture("_Top16", level16);
                    material.EnableKeyword(HeightSkipKeyword);
                    if (skipAir) material.EnableKeyword(AirSkipKeyword);
                }
                gpu?.Mark(1);
                if (soften)
                {
                    temp = Buffer(target.width, target.height);
                    mask = Buffer(target.width, target.height);
                    Graphics.Blit(heights, mask, material, 2);
                    gpu?.Mark(2);
                    Filter(mask, 3);
                    material.SetTexture("_ShadowMask", mask);
                }
                else gpu?.Mark(2);
                gpu?.Mark(3);
                if (scatter)
                {
                    if (halfAir && temp)
                    {
                        RenderTexture.ReleaseTemporary(temp);
                        temp = null;
                    }
                    if (!temp) temp = Buffer(aw, ah);
                    air = Buffer(aw, ah);
                    Graphics.Blit(heights, air, material, 4);
                    Filter(air, 5);
                    material.SetTexture("_AirMask", air);
                }
                gpu?.Mark(4);
                // Include both elevated view samples and off-screen fog between them and the sun.
                Rect fogBounds = bounds;
                Vector2 reach = sunSlope * FogHeight;
                fogBounds.xMin += Mathf.Min(0, reach.x);
                fogBounds.xMax += Mathf.Max(0, reach.x);
                fogBounds.yMin += Mathf.Min(0, reach.y) - Mathf.Max(ceiling, FogHeight);
                fogBounds.yMax += Mathf.Max(0, reach.y);
                if (points.Count > 0)
                {
                    fogBounds.min = Vector2.Min(fogBounds.min, pointBounds.min);
                    fogBounds.max = Vector2.Max(fogBounds.max, pointBounds.max);
                }
                var fogSource = points.Count > 0 || (solar && (settings.fogExtinction > 0 || (shafts && settings.fogBoost > 0)))
                    ? densitySource?.Invoke(fogBounds) : null;
                material.SetVector("_RayFogBounds", new Vector4(fogBounds.x, fogBounds.y, fogBounds.width, fogBounds.height));
                material.SetFloat("_FogExtinction", fogSource != null ? settings.fogExtinction : 0);
                fogPixelsPerUnit = 0;
                if (fogSource != null)
                {
                    int fw = Mathf.Clamp(Mathf.CeilToInt(.5f * target.width * fogBounds.width / bounds.width), 1, 2048);
                    int fh = Mathf.Clamp(Mathf.CeilToInt(.5f * target.height * fogBounds.height / bounds.height), 1, 2048);
                    localFog = points.Count > 0 ? PointFog(fw, fh) : RenderTexture.GetTemporary(fw, fh,
                        0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear);
                    if (points.Count == 0) localFog.filterMode = FilterMode.Bilinear;
                    localFog.wrapMode = TextureWrapMode.Clamp;
                    fogSource.DrawDensity(fogBounds, localFog);
                    // Generate once after every region has contributed. Direct light still samples level zero.
                    if (points.Count > 0 && NeedsFilteredMist())
                    {
                        localFog.GenerateMips();
                        fogPixelsPerUnit = fw / fogBounds.width;
                    }
                }
                material.SetTexture("_RayFog", localFog ? (Texture)localFog : Texture2D.blackTexture);
                gpu?.Mark(5);
                if (shafts)
                {
                    // Project both cloud layers once. Elevated samples look up the
                    // ground end of the same ray, including points outside the camera.
                    Vector2 shift = -LowerCloudHeight * (Vector2.up + shaftSlope);
                    float pad = Mathf.Max(2, ceiling) + Mathf.Max(0, BeamSampleRadius - 1.25f);
                    Vector2 origin = bounds.min + Vector2.Min(shift, Vector2.zero) - Vector2.one * pad;
                    Vector2 end = bounds.max + Vector2.Max(shift, Vector2.zero) + Vector2.one * pad;
                    float texels = Mathf.Clamp(.5f * target.width / bounds.width, 8, 32);
                    origin = new Vector2(Mathf.Floor(origin.x * texels), Mathf.Floor(origin.y * texels)) / texels;
                    Vector2 size = end - origin;
                    // Store both edge profiles from the same cloud noise samples.
                    var openingFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8_UNorm;
                    if (!SystemInfo.IsFormatSupported(openingFormat, UnityEngine.Experimental.Rendering.FormatUsage.Render))
                        openingFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm;
                    openings = RenderTexture.GetTemporary(Mathf.Clamp(Mathf.CeilToInt(size.x * texels), 1, 2048),
                        Mathf.Clamp(Mathf.CeilToInt(size.y * texels), 1, 2048), 0, openingFormat);
                    openings.filterMode = FilterMode.Bilinear;
                    openings.wrapMode = TextureWrapMode.Clamp;
                    material.SetVector("_OpeningBounds", new Vector4(origin.x, origin.y,
                        Mathf.Max(size.x, openings.width / texels), Mathf.Max(size.y, openings.height / texels)));
                    Graphics.Blit(Texture2D.blackTexture, openings, material, 13);
                    if (settings.prefilterShafts)
                    {
                        filteredOpenings = RenderTexture.GetTemporary(openings.descriptor);
                        filteredOpenings.filterMode = FilterMode.Bilinear;
                        filteredOpenings.wrapMode = TextureWrapMode.Clamp;
                        Graphics.Blit(openings, filteredOpenings, material, 15);
                    }
                    material.SetTexture("_Openings", filteredOpenings ? filteredOpenings : openings);
                    gpu?.Mark(6);
                    int scale = settings.quality == 0 ? 2 : settings.quality == 1 ? 3 : 4;
                    shaftLight = RenderTexture.GetTemporary((target.width + scale - 1) / scale,
                        (target.height + scale - 1) / scale, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear);
                    shaftLight.filterMode = FilterMode.Bilinear;
                    shaftLight.wrapMode = TextureWrapMode.Clamp;
                    Graphics.Blit(heights, shaftLight, material, 10);
                    material.SetTexture("_ShaftLight", shaftLight);
                }
                else gpu?.Mark(6);
                gpu?.Mark(7);
                Graphics.Blit(heights, target, material, 0);
                gpu?.Finish(localFog);
            }
            finally
            {
                gpu?.CancelIncomplete();
                RenderTexture.active = old;
                if (level4)
                {
                    material.DisableKeyword(HeightSkipKeyword);
                    material.DisableKeyword(AirSkipKeyword);
                    material.SetTexture("_Top4", null);
                    material.SetTexture("_Top16", null);
                    RenderTexture.ReleaseTemporary(level4);
                }
                if (level16) RenderTexture.ReleaseTemporary(level16);
                if (openings)
                {
                    material.SetTexture("_Openings", null);
                    RenderTexture.ReleaseTemporary(openings);
                }
                if (filteredOpenings) RenderTexture.ReleaseTemporary(filteredOpenings);
                if (shaftLight)
                {
                    material.SetTexture("_ShaftLight", null);
                    RenderTexture.ReleaseTemporary(shaftLight);
                }
                if (localFog && localFog != pointFog)
                {
                    material.SetTexture("_RayFog", null);
                    RenderTexture.ReleaseTemporary(localFog);
                }
                if (temp) RenderTexture.ReleaseTemporary(temp);
                if (air)
                {
                    material.SetTexture("_AirMask", null);
                    RenderTexture.ReleaseTemporary(air);
                }
                if (mask)
                {
                    material.SetTexture("_ShadowMask", null);
                    RenderTexture.ReleaseTemporary(mask);
                }
            }
        }
    }
}
