using System.Collections.Generic;
using TidalResonance.VFX;
using LightShape = TidalResonance.VFX.LightShape;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;
using UnityEngine.Rendering;

namespace TidalResonance.Editor
{
    internal static class HeightShapeAudit
    {
        [MenuItem("Tools/Tidal Resonance/验证高度与水面")]
        internal static void Validate()
        {
            var previous = RenderTexture.active;
            bool async = ShaderUtil.allowAsyncCompilation;
            var sea = new Material(Resources.Load<Shader>("TownSurge"));
            var water = new Material(Resources.Load<Material>("ShoreWater"));
            var target = RenderTexture.GetTemporary(192, 128, 0, RenderTextureFormat.ARGBHalf);
            var read = new Texture2D(192, 128, TextureFormat.RGBAFloat, false, true);
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                using var coverage = new MapCoverage { shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath) };
                using var renderer = new HeightLightRenderer(new HeightLightSettings { cycling = true }, coverage);
                var gate = GameObject.Find("Niaoju_1")?.GetComponentInChildren<SpriteRenderer>();
                if (!gate) throw new System.InvalidOperationException("请打开含鸟居的 Main 场景。");
                var center = (Vector2)gate.bounds.center;
                var rect = new Rect(center - new Vector2(3, 2), new Vector2(6, 4));
                renderer.SetHour(0);
                if (!renderer.Render(rect, 192, 128) || !renderer.tracked.Contains(gate))
                    throw new System.InvalidOperationException("鸟居没有写入高度场");
                int missing = 0;
                foreach (var sr in Object.FindObjectsByType<SpriteRenderer>(FindObjectsSortMode.None))
                    if (sr.enabled && sr.sprite && HeightShapeLibrary.Lookup(sr.sprite) is not (LightShape.Auto or LightShape.Ignore)
                        && !renderer.tracked.Contains(sr)) { Debug.LogWarning("未生成体积", sr); missing++; }
                RenderTexture.active = renderer.surfaces;
                read.ReadPixels(new Rect(0, 0, 192, 128), 0, 0);
                int elevated = 0;
                foreach (var c in read.GetPixels()) if (c.r > .1f && c.a != 0) elevated++;
                if (elevated < 20 || missing != 0) throw new System.InvalidOperationException($"elevated={elevated}, missing={missing}");
                renderer.BindSurge(sea);
                sea.SetVector("_Visible", new Vector4(rect.x, rect.y, rect.width, rect.height));
                Color[] Sample(Texture background, float front, float cover)
                {
                    sea.SetVector("_Surge", new Vector4(front, .5f, .4f, cover));
                    Graphics.Blit(background, target, sea);
                    RenderTexture.active = target;
                    read.ReadPixels(new Rect(0, 0, 192, 128), 0, 0);
                    return read.GetPixels();
                }
                var dry = Sample(Texture2D.whiteTexture, rect.yMin - 8, 0);
                var partial = Sample(Texture2D.whiteTexture, center.y, 0);
                var full = Sample(Texture2D.whiteTexture, rect.yMax + 2, 1);
                var dark = Sample(Texture2D.blackTexture, rect.yMax + 2, 1);
                int thin = 0, clear = 0;
                float peak = 0;
                for (int i = 0; i < dry.Length; i++)
                {
                    if (dry[i].g < .99f || Mathf.Abs(full[i].g - dark[i].g) > .002f)
                        throw new System.InvalidOperationException("浪前地面或深水遮挡错误");
                    if (partial[i].g > .15f && partial[i].g < .85f) thin++;
                    if (partial[i].g > .99f) clear++;
                    peak = Mathf.Max(peak, full[i].g);
                }
                if (thin < 100 || clear < 100) throw new System.InvalidOperationException("缺少浅水或干燥区域");

                sea.SetTexture("_Receivers", Texture2D.blackTexture);
                var flat = Sample(Texture2D.whiteTexture, center.y, 0);
                int delayed = 0;
                for (int i = 0; i < flat.Length; i++)
                    if (partial[i].g > flat[i].g + .12f) delayed++;
                if (delayed < 10) throw new System.InvalidOperationException("物体高度没有延迟淹没");

                int edges = 0;
                foreach (var edge in renderer.shores)
                    if (edge.rise > 0 && renderer.DeckRise(edge.bounds.center) > 0) edges++;
                if (edges == 0 || !renderer.TryFoot(gate, out float foot) || foot >= center.y)
                    throw new System.InvalidOperationException("缺少桥面高度或鸟居接地点");
                CheckSurfaceOrder();
                int reflected = CheckBridge(renderer, water, target, read);
                for (int pass = 0; pass < water.passCount; pass++) water.SetPass(pass);
                if (peak <= 0 || ShaderUtil.ShaderHasError(sea.shader) || ShaderUtil.ShaderHasError(water.shader) ||
                    ShaderUtil.ShaderHasError(coverage.shader)) throw new System.InvalidOperationException("水面或高度场绘制失败");
                Debug.Log($"[HeightWater] OK proxies={renderer.ProxyCount} sprites={renderer.tracked.Count} " +
                    $"elevated={elevated} peak={peak} missing={missing} shallow={thin} dry={clear} " +
                    $"bridge={edges} delayed={delayed} reflected={reflected}");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(sea);
                Object.DestroyImmediate(water);
                Object.DestroyImmediate(read);
                ShaderUtil.allowAsyncCompilation = async;
            }
        }

        private static void CheckSurfaceOrder()
        {
            // A padded wall extends below the actor's feet, while its sorting root is behind them.
            var wall = EditorUtility.CreateGameObjectWithHideFlags("Wall", HideFlags.HideAndDontSave,
                typeof(SortingGroup), typeof(SpriteRenderer));
            var actor = EditorUtility.CreateGameObjectWithHideFlags("Actor", HideFlags.HideAndDontSave,
                typeof(SortingGroup), typeof(SpriteRenderer));
            try
            {
                var building = new HeightLightRenderer.SurfaceOrder(wall.GetComponent<SpriteRenderer>(),
                    new Bounds(Vector3.zero, Vector3.one * 2));
                var visual = actor.GetComponent<SpriteRenderer>();
                actor.transform.position = Vector3.down * .1f;
                var front = new HeightLightRenderer.SurfaceOrder(visual, new Bounds(Vector3.up * .1f, Vector3.one * .4f));
                actor.transform.position = Vector3.up * .1f;
                var back = new HeightLightRenderer.SurfaceOrder(visual, new Bounds(Vector3.up * .3f, Vector3.one * .4f));
                if (front.CompareTo(building) <= 0 || back.CompareTo(building) >= 0)
                    throw new System.InvalidOperationException("角色和墙面的高度场遮挡顺序与排序组不符");
            }
            finally
            {
                Object.DestroyImmediate(actor);
                Object.DestroyImmediate(wall);
            }
        }

        private static int CheckBridge(HeightLightRenderer renderer, Material water, RenderTexture target, Texture2D pixels)
        {
            var edge = renderer.shores.Find(e => e.rise > 0 && renderer.DeckRise(e.bounds.center) > 0);
            float drop = water.GetFloat("_WaterDrop") + edge.rise;
            float size = edge.bounds.size.y;
            using var cmd = new CommandBuffer();
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(false, true, Color.clear);
            cmd.SetGlobalVector("_TidalView", new Vector4(edge.bounds.center.x, edge.foot - 2 * drop, 3 * size, 2 * size));
            cmd.SetGlobalVector("_TidalProjection", new Vector4(edge.foot, drop, water.GetFloat("_Reach"), 0));
            new ShoreGrid().DrawTile(cmd, water, water.FindPass("ReflectTile"), renderer, edge);
            cmd.SetGlobalVector("_TidalProjection", Shader.GetGlobalVector("_TidalProjection"));
            cmd.SetGlobalVector("_TidalView", Shader.GetGlobalVector("_TidalView"));
            Graphics.ExecuteCommandBuffer(cmd);
            RenderTexture.active = target;
            pixels.ReadPixels(new Rect(0, 0, pixels.width, pixels.height), 0, 0);
            var colors = pixels.GetPixels();
            int reflected = 0;
            for (int i = 0; i < colors.Length / 2; i++)
                if (colors[i].a > .1f) reflected++;
            if (reflected < 10) throw new System.InvalidOperationException("桥边倒影缺失或镜像方向错误");
            return reflected;
        }

        [MenuItem("Tools/Tidal Resonance/选中未分类的光影物件")]
        private static void SelectMissing()
        {
            var missing = new HashSet<GameObject>();
            var fixtures = new HashSet<SpriteRenderer>();
            foreach (var light in HeightPointLight.Active)
                if (light && light.includeFixture) fixtures.Add(light.GetComponentInChildren<SpriteRenderer>());

            foreach (var sr in Object.FindObjectsByType<SpriteRenderer>(FindObjectsSortMode.None))
            {
                if (!sr.enabled || !sr.sprite || sr.color.a < .2f || sr.name.Contains("Shadow") || fixtures.Contains(sr)) continue;
                var manual = sr.GetComponentInParent<HeightShapeOverride>();
                if (manual && manual.enabled && manual.shape == LightShape.Ignore) continue;
                if ((!manual || !manual.enabled || manual.shape == LightShape.Auto) &&
                    HeightShapeLibrary.Lookup(sr.sprite) == LightShape.Ignore) continue;
                if (sr.drawMode != SpriteDrawMode.Simple ||
                    HeightLightRenderer.Classify(sr, LightStructure.Key(sr.sprite)) == LightShape.Ignore)
                    missing.Add(sr.gameObject);
            }

            foreach (var map in Object.FindObjectsByType<Tilemap>(FindObjectsSortMode.None))
            {
                if (!map.TryGetComponent<TilemapRenderer>(out var renderer) || !renderer.enabled ||
                    HeightLightRenderer.Classify(renderer, null) != LightShape.Ignore) continue;
                var manual = map.GetComponentInParent<HeightShapeOverride>();
                if (manual && manual.enabled && manual.shape == LightShape.Ignore) continue;
                var sprites = new Sprite[map.GetUsedSpritesCount()];
                int count = map.GetUsedSpritesNonAlloc(sprites);
                var unknown = new HashSet<Sprite>();
                for (int i = 0; i < count; i++)
                    if (sprites[i] && HeightShapeLibrary.Lookup(sprites[i], true) == LightShape.Auto)
                        unknown.Add(sprites[i]);
                if (unknown.Count == 0) continue;
                missing.Add(map.gameObject);
                Debug.Log($"{map.name} 有 {unknown.Count} 种未分类瓦片（含地面）。", map);
            }
            Selection.objects = new List<GameObject>(missing).ToArray();
            Debug.Log($"已选中 {missing.Count} 个待检查对象。地面和辅助图形可以保持平面。");
        }
    }
}
