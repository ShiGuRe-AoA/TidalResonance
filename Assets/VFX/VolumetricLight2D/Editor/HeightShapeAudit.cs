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
        // Batch entry point. Keep the mask test independent of any particular map.
        internal static void ValidateGrass()
        {
            HeightLightValidation.CheckGrass();
            if (Application.isBatchMode && string.IsNullOrEmpty(UnityEngine.SceneManagement.SceneManager.GetActiveScene().path))
                UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/Main.unity");
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath);
            using var coverage = new MapCoverage { shader = shader };
            var settings = new HeightLightSettings { direction = 30, elevation = 48, grassTips = false };
            using var renderer = new HeightLightRenderer(settings, coverage) { view = 7 };
            var previous = RenderTexture.active;
            bool async = ShaderUtil.allowAsyncCompilation;
            var read = new Texture2D(400, 400, TextureFormat.RGBA32, false, true);
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                foreach (var sr in Object.FindObjectsByType<SpriteRenderer>(FindObjectsSortMode.InstanceID))
                {
                    if (!sr.enabled || !sr.sprite || HeightLightRenderer.Classify(sr, "") != LightShape.Tree) continue;
                    var rect = new Rect((Vector2)sr.bounds.center - new Vector2(2, 2.6f), new Vector2(4, 4));
                    Color32[] Sample(int height)
                    {
                        settings.grassHeight = height;
                        if (!renderer.Render(rect, 400, 400) || !coverage.HasGrass || ShaderUtil.ShaderHasError(shader))
                            throw new System.InvalidOperationException("无法绘制草地投影，请检查瓦片分类和光影着色器");
                        RenderTexture.active = renderer.overlay;
                        read.ReadPixels(new Rect(0, 0, 400, 400), 0, 0);
                        return read.GetPixels32();
                    }
                    int CountChanges(float softness)
                    {
                        settings.softness = softness;
                        var flat = Sample(0);
                        var grass = Sample(4);
                        int count = 0;
                        for (int i = 0; i < flat.Length; ++i)
                            if (flat[i].r != grass[i].r) ++count;
                        return count;
                    }
                    int hard = CountChanges(0);
                    if (hard == 0) continue;
                    int soft = CountChanges(.5f);
                    if (soft == 0) continue;
                    Debug.Log($"[GrassShadow] scene={sr.sprite.name} hard={hard} soft={soft}");
                    return;
                }
                throw new System.InvalidOperationException("未找到草地上产生草形投影的树木");
            }
            finally
            {
                RenderTexture.active = previous;
                ShaderUtil.allowAsyncCompilation = async;
                Object.DestroyImmediate(read);
            }
        }

        [MenuItem("Tools/Tidal Resonance/验证高度与水面")]
        internal static void Validate()
        {
            if (Application.isBatchMode && string.IsNullOrEmpty(UnityEngine.SceneManagement.SceneManager.GetActiveScene().path))
                UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/Main.unity");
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
                sea.SetVector("_WaterProfile", TownFlood.WaterProfile);
                sea.SetVector("_Visible", new Vector4(rect.x, rect.y, rect.width, rect.height));
                // Isolate the sea in the shared grading pass. Dry test pixels must
                // retain their exact background for the opacity comparisons below.
                RenderTexture.active = renderer.overlay;
                GL.Clear(false, true, Color.clear);
                renderer.material.SetTexture("_GradeOverlay", renderer.overlay);
                renderer.material.SetTexture("_MapMask", Texture2D.blackTexture);
                renderer.material.SetFloat("_WeatherDifference", 0);
                renderer.material.SetFloat("_DayExposure", renderer.DayExposure);
                bool unlit = false;
                Color[] Sample(Texture background, float front, float cover, float seconds = .5f, float flow = .4f)
                {
                    sea.SetVector("_Surge", new Vector4(front, seconds, flow, cover));
                    DrawSample(renderer, sea, background, target, !unlit);
                    RenderTexture.active = target;
                    read.ReadPixels(new Rect(0, 0, 192, 128), 0, 0);
                    return read.GetPixels();
                }
                var dry = Sample(Texture2D.whiteTexture, rect.yMin - 8, 0);
                var partial = Sample(Texture2D.whiteTexture, center.y, 0);
                var full = Sample(Texture2D.whiteTexture, rect.yMax + 2, 1);
                var dark = Sample(Texture2D.blackTexture, rect.yMax + 2, 1);
                int flooded = 0, clear = 0;
                float peak = 0;
                for (int i = 0; i < dry.Length; i++)
                {
                    if (dry[i].g < .99f || Mathf.Abs(full[i].g - dark[i].g) > .002f)
                        throw new System.InvalidOperationException("浪前地面或深水遮挡错误");
                    if (partial[i].g < .15f) flooded++;
                    if (partial[i].g > .99f) clear++;
                    peak = Mathf.Max(peak, full[i].g);
                }
                if (flooded < 100 || clear < 100) throw new System.InvalidOperationException("缺少水面或干燥区域");

                // Measure foam coverage on unlit pixels, independently of the active LUT.
                void BindUnlit()
                {
                    unlit = true;
                    renderer.BindSurge(sea);
                }
                BindUnlit();
                float breakerScale = sea.GetFloat("_BreakerScale");
                var roof = new Texture2D(192, 128, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point };
                try
                {
                    // Upright post at the centre of the frame. R is its height and G
                    // is its projected offset from the foot, as on a standing actor.
                    var surface = new Color[192 * 128];
                    for (int y = 64; y < 112; y++)
                    {
                        float height = (y - 64) / 32f;
                        surface[y * 192 + 96] = new Color(height * sea.GetFloat("_HeightScale"), height, 0, 1);
                    }
                    roof.SetPixels(surface);
                    roof.Apply();
                    sea.SetTexture("_Receivers", roof);
                    int WetRows(float advance)
                    {
                        var post = Sample(Texture2D.blackTexture, center.y + advance, 0);
                        int rows = 0;
                        for (int y = 64; y < 112; y++)
                            if (post[y * 192 + 96].g > .001f) rows++;
                        return rows;
                    }
                    int tipRows = WetRows(.75f);
                    // Sweep across the post, compensating for the broad swell at its foot.
                    float start = -TownFlood.Crest(0, center.x, .5f);
                    int peakRows = 0;
                    for (int step = 1; step <= 5; step++)
                        peakRows = Mathf.Max(peakRows, WetRows(start + step * .08f));
                    int wakeRows = WetRows(start + .68f);
                    // At 32 px/unit the raised foam should crest above the following
                    // sheet without reaching high enough to hide the actor's body.
                    if (peakRows < 4 || peakRows > 6 || wakeRows < 1 || peakRows <= wakeRows)
                        throw new System.InvalidOperationException($"浪脊未抬高或浪后未回落 peak={peakRows} wake={wakeRows}");

                    // The dry upper part of the post must not deflect water or create foam.
                    float strength = sea.GetFloat("_ReflectionStrength");
                    sea.SetFloat("_ReflectionStrength", 0);
                    var standing = Sample(Texture2D.blackTexture, center.y + 1.8f, 0);
                    // Keep the wet base in both samples. Its splash can reach pixels
                    // alongside the dry section even when that section is absent.
                    for (int y = 84; y < 112; y++) surface[y * 192 + 96] = default;
                    roof.SetPixels(surface);
                    roof.Apply();
                    var truncated = Sample(Texture2D.blackTexture, center.y + 1.8f, 0);
                    sea.SetFloat("_ReflectionStrength", strength);
                    for (int y = 0; y < 128; y++)
                    for (int x = 65; x < 128; x++)
                    {
                        int i = y*192+x;
                        if (x != 96 && Mathf.Abs(standing[i].g - truncated[i].g) > .001f)
                            throw new System.InvalidOperationException("高出水面的轮廓产生了接触白沫或扰动");
                    }

                    // Widen the post into a wall. The mean should follow the original slope
                    // while the waterline moves across the wall even at fixed front position.
                    for (int y = 64; y < 112; y++)
                    {
                        float height = (y - 64) / 32f;
                        var row = new Color(height * sea.GetFloat("_HeightScale"), height, 0, 1);
                        for (int x = 0; x < 192; x++) surface[y * 192 + x] = row;
                    }
                    roof.SetPixels(surface);
                    roof.Apply();
                    float WallRows(float advance, float seconds, int[] rows = null)
                    {
                        var wall = Sample(Texture2D.blackTexture, center.y + advance, 0, seconds);
                        int total = 0;
                        for (int x = 0; x < 192; x++)
                        {
                            int count = 0;
                            for (int y = 64; y < 112; y++)
                            {
                                if (wall[y * 192 + x].g <= .001f) continue;
                                if (count != y - 64) throw new System.InvalidOperationException($"墙面水线断裂 x={x} y={y}");
                                count++;
                            }
                            if (rows != null) rows[x] = count;
                            total += count;
                        }
                        return total / 192f;
                    }
                    float before = WallRows(1.7f, .5f), middleRows = WallRows(2.1f, .5f), after = WallRows(2.5f, .5f);
                    var first = new int[192];
                    var second = new int[192];
                    float deepRows = WallRows(3.2f, .5f, first);
                    WallRows(3.2f, .9f, second);
                    int range = Mathf.Max(first) - Mathf.Min(first);
                    int moved = 0;
                    for (int x = 0; x < first.Length; x++)
                        if (Mathf.Abs(first[x] - second[x]) >= 2) moved++;
                    if (range < 4 || range > 9 || moved < 48)
                        throw new System.InvalidOperationException($"墙面水线起伏异常 range={range} moved={moved}");
                    if (tipRows < 1 || tipRows > 4 || middleRows < 8 || middleRows > 11 || deepRows < 19 ||
                        before <= tipRows || middleRows <= before || after <= middleRows || deepRows <= after ||
                        Mathf.Abs((after - middleRows) - (middleRows - before)) > 2)
                        throw new System.InvalidOperationException($"水深过渡异常 {tipRows}/{before}/{middleRows}/{after}/{deepRows}");
                    Debug.Log($"[HeightWater] wall range={range} moved={moved}/192 mean={deepRows:F2}");

                    // One continuous facade with a nine-pixel projection in the middle.
                    // Trace the visible rim across both corners, starting at the dry wall.
                    float heightScale = sea.GetFloat("_HeightScale");
                    System.Array.Clear(surface, 0, surface.Length);
                    for (int x = 0; x < 192; x++)
                    {
                        int bottom = x >= 72 && x < 120 ? 55 : 64;
                        for (int y = bottom; y < 112; y++)
                        {
                            float height = (y - bottom) / 32f;
                            surface[y * 192 + x] = new Color(height * heightScale, height, 0, 1);
                        }
                    }
                    roof.SetPixels(surface);
                    roof.Apply();
                    var facade = Sample(Texture2D.blackTexture, center.y + 3.2f, 0);
                    int lastTop = 0, lastBottom = 0, largestStep = 0;
                    for (int x = 0; x < 192; x++)
                    {
                        int top = 111;
                        while (top >= 55 && facade[top * 192 + x].g <= .001f) top--;
                        int bottom = top;
                        while (bottom >= 55 && facade[bottom * 192 + x].r >= .31f) bottom--;
                        if (top - bottom < 2 || (x > 0 && (top <= lastBottom || lastTop <= bottom)))
                            throw new System.InvalidOperationException($"墙面厚沫未连通 x={x} y={top}");
                        if (x > 0) largestStep = Mathf.Max(largestStep, Mathf.Abs(top - lastTop));
                        lastTop = top;
                        lastBottom = bottom;
                    }
                    if (largestStep > 3)
                        throw new System.InvalidOperationException($"墙面厚沫拐角落差过大 step={largestStep}");

                    // Projected roof plateau. Even when the next sample overhead
                    // is sky, the last dry rows should meet a continuous white rim.
                    System.Array.Clear(surface, 0, surface.Length);
                    const float ridge = 2.4f;
                    for (int y = 32; y < 72; y++)
                    for (int x = 0; x < 192; x++)
                        surface[y * 192 + x] = new Color(ridge * heightScale, ridge, 0, 1);
                    roof.SetPixels(surface);
                    roof.Apply();
                    float ridgeFront = center.y + 4.46f;
                    var crestLine = Sample(Texture2D.blackTexture, ridgeFront, 0);
                    int broken = 0, checkedColumns = 0;
                    for (int x = 0; x < 192; x++)
                    {
                        int top = 71;
                        while (top >= 32 && crestLine[top * 192 + x].g <= .001f) top--;
                        if (top == 71) continue;
                        checkedColumns++;
                        if (top < 34 || crestLine[top * 192 + x].r < .31f ||
                            crestLine[(top - 1) * 192 + x].r < .31f) broken++;
                    }
                    Debug.Log($"[HeightWater] roof gaps={broken}/{checkedColumns}");
                    if (checkedColumns < 100 || broken > 0)
                        throw new System.InvalidOperationException("平缓屋面水线的厚沫未连通");

                    // Advance the breaker by 10.56 pixels in 100 ms at follow speed.
                    // Bright strands in the wake should fade on the same water pixels.
                    const float dt = .1f, travel = 3.3f * dt;
                    float nextFlow = .4f + .18f * travel + .32f * dt; // TownFlood.AdvanceFront
                    var following = Sample(Texture2D.blackTexture, ridgeFront + travel, 0, .5f + dt, nextFlow);
                    int drawn = 0, retained = 0, revealed = 0, filled = 0;
                    for (int i = 46 * 192; i < 54 * 192; i++)
                    {
                        // Existing holes should widen while most of the ridges remain.
                        if (crestLine[i].r > .12f && following[i].r < .07f) revealed++;
                        if (crestLine[i].r < .07f && following[i].r > .12f) filled++;
                        if (crestLine[i].r < .20f) continue;
                        drawn++;
                        if (following[i].r > .10f) retained++;
                    }
                    Debug.Log($"[HeightWater] lace retained={retained}/{drawn} revealed={revealed} filled={filled}");
                    if (revealed <= filled)
                        throw new System.InvalidOperationException("浪头经过后残沫未逐渐露出水面");
                    if (drawn < 100 || retained < .70f * drawn)
                        throw new System.InvalidOperationException("浪头推进后淡沫网纹未在原处滞留");

                    // Follow one 0.02-unit step of foam drift. With the mean waterline
                    // fixed in view, individual holes must still open and close.
                    const float shift = .02f;
                    sea.SetVector("_Visible", new Vector4(rect.x, rect.y + shift, rect.width, rect.height));
                    var evolved = Sample(Texture2D.blackTexture, ridgeFront + shift, 0, .5f + shift / .045f);
                    sea.SetVector("_Visible", new Vector4(rect.x, rect.y, rect.width, rect.height));
                    int opened = 0, closed = 0;
                    for (int i = 46 * 192; i < 54 * 192; i++)
                    {
                        if (crestLine[i].r > .18f && evolved[i].r < .07f) opened++;
                        if (crestLine[i].r < .07f && evolved[i].r > .18f) closed++;
                    }
                    Debug.Log($"[HeightWater] lace opened={opened} closed={closed}");
                    if (opened < 80 || closed < 80)
                        throw new System.InvalidOperationException("淡沫网纹只在平移，缺少局部变化");

                    // Compare the same strip behind the roof's moving waterline under
                    // the midnight grade. Net openings must still show the water.
                    unlit = false;
                    renderer.BindSurge(sea);
                    sea.SetTexture("_Receivers", roof);
                    var nightRidge = Sample(Texture2D.blackTexture, ridgeFront, 0);
                    var pastRidge = Sample(Texture2D.blackTexture, ridgeFront + 2, 0);
                    sea.SetTexture("_Receivers", Texture2D.blackTexture);
                    var bareWater = Sample(Texture2D.blackTexture, ridgeFront, 0);
                    var clearSea = Sample(Texture2D.blackTexture, ridgeFront + 2, 0);
                    int visible = 0, openings = 0;
                    for (int i = 40 * 192; i < 54 * 192; i++)
                    {
                        float gain = nightRidge[i].g - bareWater[i].g;
                        if (gain > .003f && crestLine[i].r > .20f) visible++;
                        if (Mathf.Abs(gain) < .0001f && crestLine[i].r < .08f) openings++;
                        if (Mathf.Abs(pastRidge[i].g - clearSea[i].g) > .001f)
                            throw new System.InvalidOperationException("屋顶没入深水后网纹未消退");
                    }
                    Debug.Log($"[HeightWater] night lace visible={visible} openings={openings}");
                    if (SceneColorVolume.Supported && (visible < 200 || openings < 200))
                        throw new System.InvalidOperationException("夜间屋面网纹不明显或网眼被填满");
                    BindUnlit();

                    // On a flat high roof the top must stay dry until overtopped.
                    System.Array.Clear(surface, 0, surface.Length);
                    for (int y = 40; y < 88; y++)
                    for (int x = 64; x < 128; x++)
                        surface[y * 192 + x] = new Color(2.5f * sea.GetFloat("_HeightScale"), 0, 0, 1);
                    roof.SetPixels(surface);
                    roof.Apply();
                    sea.SetTexture("_Receivers", roof);
                    var darkRoof = Sample(Texture2D.blackTexture, center.y + 1.45f, 0);
                    var brightRoof = Sample(roof, center.y + 1.45f, 0);
                    sea.SetFloat("_ReflectionStrength", 0);
                    var early = Sample(Texture2D.blackTexture, center.y + .8f, 0);
                    var late = Sample(Texture2D.blackTexture, center.y + 2.6f, 0);
                    var impact = Sample(Texture2D.blackTexture, center.y + 1.45f, 0);
                    sea.SetFloat("_ReflectionStrength", strength);
                    sea.SetTexture("_Receivers", Texture2D.blackTexture);
                    var open = Sample(Texture2D.blackTexture, center.y + 1.45f, 0);
                    sea.SetTexture("_Receivers", roof);
                    int mirror = 0, occluded = 0;
                    for (int y = 0; y < 40; y++)
                    for (int x = 64; x < 128; x++)
                    {
                        int i = y * 192 + x;
                        if (brightRoof[i].r > darkRoof[i].r + .01f) mirror++;
                        else if (y >= 36 && impact[i].r > open[i].r + .04f &&
                            Mathf.Abs(brightRoof[i].r - darkRoof[i].r) < .001f) occluded++;
                    }
                    if (mirror < 10) throw new System.InvalidOperationException("水线上方的屋顶没有倒影");
                    if (occluded < 64) throw new System.InvalidOperationException("接触白沫未遮住倒影");
                    // The last row of this roof clears around advance 7.75, plus local chop.
                    // Sample the water immediately above it, away from the main breaker.
                    int CapPixels(Color[] frame, int left = 64, int right = 128)
                    {
                        int count = 0;
                        for (int y = 88; y < 98; y++)
                        for (int x = left; x < right; x++)
                            if (frame[y * 192 + x].r >= .31f) count++;
                        return count;
                    }
                    var cresting = Sample(Texture2D.blackTexture, center.y + 7.4f, 0);
                    // With the main wake clear of this roof, both scales must give
                    // identical contact foam, including the faint outer film.
                    sea.SetFloat("_BreakerScale", 1);
                    var originalRim = Sample(Texture2D.blackTexture, center.y + 7.4f, 0);
                    sea.SetFloat("_BreakerScale", breakerScale);
                    for (int i = 0; i < cresting.Length; i++)
                        if (Mathf.Abs(cresting[i].r - originalRim[i].r) > .001f)
                            throw new System.InvalidOperationException("主浪加宽改变了独立的屋顶接触沫");
                    var submerged = Sample(Texture2D.blackTexture, center.y + 7.96f, 0);
                    int exposed = CapPixels(cresting), justUnder = CapPixels(submerged);
                    int fading = CapPixels(Sample(Texture2D.blackTexture, center.y + 8.35f, 0));
                    for (int y = 52; y < 76; y++)
                    for (int x = 76; x < 116; x++)
                        if (submerged[y * 192 + x].r >= .31f)
                            throw new System.InvalidOperationException("已没入水下的平屋顶内部出现厚沫");
                    var coveredRoof = Sample(roof, rect.yMax + 7, 0);
                    var overtopped = Sample(Texture2D.blackTexture, rect.yMax + 7, 0);
                    // Same owner, different local heights. The lower half clears first.
                    var stepped = (Color[])surface.Clone();
                    for (int y = 40; y < 88; y++)
                    for (int x = 64; x < 96; x++) stepped[y * 192 + x].r *= .5f;
                    roof.SetPixels(stepped);
                    roof.Apply();
                    var split = Sample(Texture2D.blackTexture, center.y + 7.4f, 0);
                    // A bright thread from the high side can reach the low half.
                    // Remove only the submerged half and compare the same moving pattern.
                    for (int y = 40; y < 88; y++)
                        System.Array.Clear(stepped, y * 192 + 64, 32);
                    roof.SetPixels(stepped);
                    roof.Apply();
                    var highOnly = Sample(Texture2D.blackTexture, center.y + 7.4f, 0);
                    for (int y = 88; y < 98; y++)
                    for (int x = 64; x < 96; x++)
                        if (Mathf.Abs(split[y * 192 + x].r - highOnly[y * 192 + x].r) > .001f)
                            throw new System.InvalidOperationException("已淹没的低处仍在产生白沫");
                    if (CapPixels(split, 108, 128) < 20)
                        throw new System.InvalidOperationException("高处水线仍应保留厚沫");
                    for (int i = 0; i < surface.Length; i++) surface[i].r *= 3;
                    roof.SetPixels(surface);
                    roof.Apply();
                    var high = Sample(Texture2D.blackTexture, rect.yMax + 5, 0);
                    sea.SetTexture("_Receivers", Texture2D.blackTexture);
                    var deep = Sample(Texture2D.blackTexture, rect.yMax + 7, 0);
                    int foam = 0, diagonal = 0;
                    int roots = 0;
                    float nearLace = 0, farLace = 0;
                    for (int i = 0; i < impact.Length; i++)
                    {
                        int x = i % 192, y = i / 192;
                        if (surface[i].a > 0 && (impact[i].g > .001f || high[i].g > .001f))
                            throw new System.InvalidOperationException("水位未到时浪花穿过屋顶");
                        // The outer probe reaches at most 1.17 world units (38 pixels).
                        bool nearRoof = x >= 26 && x < 166 && y >= 2 && y < 126;
                        if ((!nearRoof && Mathf.Abs(impact[i].g - open[i].g) > .001f) ||
                            Mathf.Abs(overtopped[i].g - deep[i].g) > .001f ||
                            Mathf.Abs(coveredRoof[i].r - deep[i].r) > .001f)
                            throw new System.InvalidOperationException("浪花超出接触带或越顶后未消退");
                        // Outside the dense rim, roots should approach solid foam colour.
                        // Compare equally wide strips of lace, clear of the main breaker.
                        if (y >= 48 && y < 80 && (x < 64 || x >= 128))
                        {
                            int offset = x < 64 ? 64 - x : x - 127;
                            if (offset >= 12 && offset < 18)
                            {
                                if (late[i].r >= .31f) roots++;
                                nearLace += late[i].r;
                            }
                            if (offset >= 25 && offset < 31) farLace += late[i].r;
                        }
                        if (impact[i].r > open[i].r + .04f)
                        {
                            foam++;
                            // Four axis-aligned probes cannot reach past the corners.
                            if ((x < 64 || x >= 128) && (y < 40 || y >= 88)) diagonal++;
                        }
                    }
                    if (diagonal < 12) throw new System.InvalidOperationException("屋顶斜角缺少接触白沫");
                    Debug.Log($"[HeightWater] roots={roots} inner={nearLace:F2} outer={farLace:F2}");
                    if (roots < 12 || nearLace < 1.5f * farLace)
                        throw new System.InvalidOperationException("厚沫外侧的网纹应近亮远淡");
                    // Compare the same flanks after initial impact and later rise.
                    // Subtract open water so the travelling breaker doesn't count.
                    (int extent, int core) Spread(Color[] wet, Color[] baseline)
                    {
                        int extent = 0, core = 0;
                        for (int y = 56; y < 72; y++)
                        for (int offset = 1; offset <= 32; offset++)
                        for (int side = 0; side < 2; side++)
                        {
                            int i = y*192 + (side == 0 ? 64-offset : 127+offset);
                            float gain = wet[i].r - baseline[i].r;
                            if (offset > 11 && gain > .04f && wet[i].r < .31f) extent++;
                            if (offset <= 4 && wet[i].r >= .31f && baseline[i].r < .31f) core++;
                        }
                        return (extent, core);
                    }
                    var initial = Spread(early, Sample(Texture2D.blackTexture, center.y + .8f, 0));
                    var spread = Spread(late, Sample(Texture2D.blackTexture, center.y + 2.6f, 0));
                    Debug.Log($"[HeightWater] foam initial={initial} spread={spread} cap={exposed}/{justUnder}/{fading}");
                    if (spread.extent < initial.extent + 64 || spread.core < 64 || exposed < 64)
                        throw new System.InvalidOperationException("未淹没时应同时保留内圈厚沫和外扩网纹");
                    if (justUnder < 32 || fading == 0 || fading >= justUnder)
                        throw new System.InvalidOperationException("完全淹没后厚沫应逐渐消退");
                    // At 32 px/unit the 224 px perimeter should gain at least two rows on average.
                    if (foam < 224 * 2) throw new System.InvalidOperationException("水与屋顶接触处缺少白沫");
                }
                finally { Object.DestroyImmediate(roof); }
                unlit = false;
                renderer.BindSurge(sea);
                sea.SetTexture("_Receivers", Texture2D.blackTexture);
                var flat = Sample(Texture2D.whiteTexture, center.y, 0);
                var flatDark = Sample(Texture2D.blackTexture, center.y, 0);
                // No elevated objects on this flat fixture. Dry pixels retain their full
                // background, while every wet or foamy pixel must reject it entirely.
                for (int i = 0; i < flat.Length; i++)
                {
                    float transmission = flat[i].g - flatDark[i].g;
                    if (transmission > .002f && transmission < .998f)
                        throw new System.InvalidOperationException("海水或白沫透出了水底");
                }
                int delayed = 0;
                for (int i = 0; i < flat.Length; i++)
                    if (partial[i].g > flat[i].g + .12f) delayed++;
                if (delayed < 10) throw new System.InvalidOperationException("物体高度没有延迟淹没");

                // Compare the clear water bands under the midnight LUT.
                sea.SetFloat("_FoamSpread", 0);
                // Leave 100 rows below the mean front for the expanded wake.
                float foamFront = center.y + 36 / 32f;
                var compactNight = Sample(Texture2D.blackTexture, foamFront, 0);
                // Keep the water colour samples clear of the wider crest's spray.
                sea.SetFloat("_BreakerScale", 1);
                // Average three open-water strips 2.1, 3.9 and 5.7 units behind the
                // mean front. No whitecaps, reflected objects or terrain in these bands.
                var slope = Sample(Texture2D.blackTexture, center.y + 3.9f, 0);
                float Luminance(int firstRow)
                {
                    float sum = 0;
                    for (int i = firstRow * 192; i < (firstRow + 12) * 192; i++)
                    {
                        Color c = slope[i];
                        sum += .213f*c.r + .715f*c.g + .072f*c.b;
                    }
                    return sum / (12 * 192);
                }
                float shoal = Luminance(116), middle = Luminance(58), offshore = Luminance(0);
                if (shoal < 1.3f * middle || middle < 1.15f * offshore || offshore <= 0)
                    throw new System.InvalidOperationException($"海面纵深色差不足 {shoal:F5}/{middle:F5}/{offshore:F5}");
                if (SceneColorVolume.CanBake)
                {
                    Color deep = Color.clear;
                    for (int i = 0; i < 12 * 192; i++) deep += slope[i];
                    if (deep.g < .6f * deep.b || deep.b < .8f * deep.g || deep.g < 1.5f * deep.r)
                        throw new System.InvalidOperationException($"午夜深水偏离青色 {deep / (12 * 192):F4}");
                }

                int edges = 0;
                foreach (var edge in renderer.shores)
                    if (edge.rise > 0 && renderer.DeckRise(edge.bounds.center) > 0) edges++;
                if (edges == 0 || !renderer.TryFoot(gate, out float foot) || foot >= center.y)
                    throw new System.InvalidOperationException("缺少桥面高度或鸟居接地点");

                // Capture unlit colours. Even a glint has red < .18, solid foam >= .32.
                BindUnlit();
                sea.SetTexture("_Receivers", Texture2D.blackTexture);
                foreach (var c in Sample(Texture2D.blackTexture, center.y + 3.9f, 0))
                    if (c.g <= 1.1f*c.b || c.b <= 2*c.r)
                        throw new System.InvalidOperationException($"浅滩或深水原色偏离青绿色 {c:F4}");
                sea.SetFloat("_FoamSpread", 1);
                var narrow = Sample(Texture2D.blackTexture, foamFront, 0);
                sea.SetFloat("_BreakerScale", breakerScale);
                sea.SetFloat("_FoamSpread", 0);
                var compact = Sample(Texture2D.blackTexture, foamFront, 0);
                sea.SetFloat("_FoamSpread", 1);
                var daylight = Sample(Texture2D.blackTexture, foamFront, 0);
                int strands = 0;
                int narrowCap = 0, wideCap = 0, narrowFilm = 0, wideFilm = 0;
                int breaker = 0, secondary = 0, waterSamples = 0;
                float tip = 0, tail = 0;
                for (int x = 0; x < 192; x++)
                {
                    float crest = TownFlood.Crest(foamFront, rect.xMin + (x + .5f) / 32, .5f);
                    int row = Mathf.FloorToInt((crest - rect.yMin) * 32);
                    // At 32 px/unit, check the first .5 unit and reject a second
                    // white band 1.625 to 2.5 units behind the mean front.
                    for (int j = 1; j <= 16; j++)
                        if (daylight[(row-j)*192+x].r > .3f) breaker++;
                    for (int y = 20; y < 48; y++)
                        if (daylight[y*192+x].r > .3f) secondary++;
                    for (int j = 40; j <= 80; j++)
                    {
                        int i = (row-j)*192+x;
                        if (daylight[i].r > compact[i].r + .04f) strands++;
                    }
                    // Compare both footprints at the same phase, position and pixel scale.
                    for (int j = 1; j <= 80; j++)
                    {
                        int i = (row-j)*192+x;
                        if (narrow[i].r > .3f) narrowCap++;
                        else if (narrow[i].r > .18f) narrowFilm++;
                        if (daylight[i].r > .3f) wideCap++;
                        else if (daylight[i].r > .18f) wideFilm++;
                    }
                    // Compare water colour only where neither sample contains foam.
                    int near = (row-40)*192+x, far = (row-70)*192+x;
                    if (compact[near].r > .3f || compact[far].r > .3f) continue;
                    tip += compactNight[near].g;
                    tail += compactNight[far].g;
                    waterSamples++;
                }
                Debug.Log($"[HeightWater] main cap={narrowCap}/{wideCap} film={narrowFilm}/{wideFilm}");
                if (wideCap < 1.6f*narrowCap || wideCap > 2.4f*narrowCap ||
                    wideFilm < 1.6f*narrowFilm || wideFilm > 2.4f*narrowFilm)
                    throw new System.InvalidOperationException("主浪厚沫和薄沫未按预期加宽");
                // The outer wash should brighten part of the water while leaving gaps.
                if (strands < 192 * 41 * .15f || strands > 192 * 41 * .8f)
                    throw new System.InvalidOperationException($"主浪后缘缺少网状泡沫或铺得过满 strands={strands}");
                if (breaker < 192 * 16 * .7f || secondary > 192 * 28 * .05f)
                    throw new System.InvalidOperationException($"主浪白沫过薄或后排成线 breaker={breaker} secondary={secondary}");
                if (waterSamples < 96 || tip <= tail)
                    throw new System.InvalidOperationException("浅水缺少相对深水的色差");

                CheckSurgeZoom();
                CheckSurfaceOrder();
                int reflected = CheckBridge(renderer, water, target, read);
                CheckColorVolume(renderer, target, read, sea, daylight);
                CheckWaterLight(renderer, target, read, sea, rect);
                for (int pass = 0; pass < water.passCount; pass++) water.SetPass(pass);
                if (peak <= 0 || ShaderUtil.ShaderHasError(sea.shader) || ShaderUtil.ShaderHasError(water.shader) ||
                    ShaderUtil.ShaderHasError(coverage.shader)) throw new System.InvalidOperationException("水面或高度场绘制失败");
                Debug.Log($"[HeightWater] OK proxies={renderer.ProxyCount} sprites={renderer.tracked.Count} " +
                    $"elevated={elevated} peak={peak} missing={missing} wet={flooded} dry={clear} " +
                    $"bridge={edges} delayed={delayed} reflected={reflected} " +
                    $"gradient={shoal:F5}/{middle:F5}/{offshore:F5} " +
                    $"breaker={breaker} secondary={secondary} strands={strands} tip={tip / waterSamples:F3} tail={tail / waterSamples:F3}");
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

        [MenuItem("Tools/Tidal Resonance/验证默认昼夜色体")]
        private static void CheckBakedVolumes()
        {
            if (!SceneColorVolume.CanBake) throw new System.InvalidOperationException("当前设备无法生成对照色体");
            var keys = new HeightLightSettings().dayKeys;
            using var live = new SceneColorVolume();
            using var stored = new SceneColorVolume();
            stored.UseBaked(null);
            var material = new Material(AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath));
            float peak = 0;
            try
            {
                for (int i = 0; i < keys.Length; i++)
                {
                    if (!stored.Bind(material, keys, i, .5f, 1) || stored.BakeCount != 0)
                        throw new System.InvalidOperationException("未能直接使用已烘焙色体");
                    var a = material.GetTexture("_GradeA") as Texture3D;
                    var b = material.GetTexture("_GradeB") as Texture3D;
                    if (!a || !b || a.name != SceneColorVolume.FileName(keys[i].hour) ||
                        b.name != SceneColorVolume.FileName(keys[(i + 1) % keys.Length].hour) ||
                        a.isReadable || a.mipmapCount != 1 || a.filterMode != FilterMode.Bilinear || a.wrapMode != TextureWrapMode.Clamp)
                        throw new System.InvalidOperationException($"色体导入或绑定异常 {a} / {b}");
                    var lhs = SceneColorBaker.Read(live.Preview(keys, i));
                    var rhs = SceneColorBaker.Read(a);
                    for (int j = 0; j < lhs.Length; j++)
                    {
                        Color d = lhs[j] - rhs[j];
                        peak = Mathf.Max(peak, Mathf.Max(Mathf.Abs(d.r), Mathf.Max(Mathf.Abs(d.g), Mathf.Abs(d.b))));
                        if (!(peak <= .001f))
                            throw new System.InvalidOperationException($"{a.name} 格点 {j} 与默认值不符 {lhs[j]:F6} / {rhs[j]:F6}");
                    }
                }
                Debug.Log($"[LUT] 默认色体验证通过，时刻 {keys.Length}，最大 OKLab 通道误差 {peak}，运行时烘焙 {stored.BakeCount}");
            }
            finally { Object.DestroyImmediate(material); }
        }

        private static void DrawSample(HeightLightRenderer renderer, Material sea, Texture background,
            RenderTexture target, bool grade)
        {
            renderer.BuildSurge(sea, target.width, target.height);
            Graphics.Blit(background, target);
            using var cmd = new CommandBuffer();
            HeightLightRenderer.PaintSurge(cmd, target, sea);
            if (grade && renderer.BindColorVolume())
            {
                int source = Shader.PropertyToID("_WaterAuditSource");
                cmd.GetTemporaryRT(source, target.descriptor, FilterMode.Point);
                cmd.Blit(target, source);
                cmd.Blit(source, target, renderer.material, renderer.material.FindPass("SceneColorVolume"));
                cmd.ReleaseTemporaryRT(source);
            }
            HeightLightRenderer.ReflectSurge(cmd, target, target.descriptor, sea);
            Graphics.ExecuteCommandBuffer(cmd);
        }

        // Drive the same full-screen pass as Main with isolated, unlit swatches.
        private static void CheckColorVolume(HeightLightRenderer renderer, RenderTexture target, Texture2D read,
            Material sea, Color[] unlit)
        {
            if (!SceneColorVolume.CanBake) return;
            var settings = renderer.settings;
            var material = renderer.material;
            var tile = new Texture2D(2, 1, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
            Color blue = new Color(.012f, .369f, .855f);
            Color wood = new Color(.635f, .302f, .098f);
            try
            {
                tile.SetPixels(new[] { blue, wood });
                tile.Apply();
                material.SetTexture("_MapMask", Texture2D.whiteTexture);
                material.SetVector("_MapUV", new Vector4(0,0,1,1));
                material.SetFloat("_WeatherDifference", 0);
                material.SetFloat("_DayExposure", 1);
                RenderTexture.active = renderer.overlay;
                GL.Clear(false, true, Color.clear);
                material.SetTexture("_GradeOverlay", renderer.overlay);
                int pass = material.FindPass("SceneColorVolume");
                (Color water, Color bridge) Sample(float hour)
                {
                    renderer.SetHour(hour);
                    if (pass < 0 || !renderer.BindColorVolume())
                        throw new System.InvalidOperationException("三维色体未启用");
                    material.SetVector("_AmbientGain", HeightLightRenderer.AmbientGain(renderer.CurrentSkyTint));
                    Graphics.Blit(tile, target, material, pass);
                    RenderTexture.active = target;
                    read.ReadPixels(new Rect(0,0,192,128), 0,0);
                    return (read.GetPixel(48,64), read.GetPixel(144,64));
                }
                // The grading pass writes RGB only. Alpha belongs to the camera.
                float Error(Color a, Color b)
                {
                    Color d = a - b;
                    return d.r*d.r + d.g*d.g + d.b*d.b;
                }
                var noon = Sample(12);
                var midnight = Sample(0);
                int bakes = renderer.colorVolume.BakeCount;
                Sample(1);
                if (renderer.colorVolume.BakeCount != bakes || Error(noon.water, blue) > .0001f ||
                    Error(noon.bridge, wood) > .0001f || midnight.water.g <= 0 ||
                    midnight.water.b < midnight.water.g || midnight.water.b > midnight.water.g * 3.4f)
                    throw new System.InvalidOperationException($"昼夜色体或缓存异常 noon={noon.water:F4} night={midnight.water:F4}");
                if (Error(Sample(23.99f).water, midnight.water) > .00001f || renderer.colorVolume.BakeCount != bakes + 1)
                    throw new System.InvalidOperationException("午夜色体过渡不连续");

                renderer.colorVolume.PreviewProfile(null);
                bakes = renderer.colorVolume.BakeCount;
                if (Error(Sample(12).water, noon.water) > .00001f ||
                    Error(Sample(23.99f).water, midnight.water) > .00001f || renderer.colorVolume.BakeCount != bakes)
                    throw new System.InvalidOperationException("烘焙色体与预览不一致或重复烘焙");

                // Treat the frozen surge as a sprite. Its graded pixels must match the
                // live shader at every key and between keys, including foam and glints.
                var sprite = new Texture2D(read.width, read.height, TextureFormat.RGBAFloat, false, true)
                    { filterMode = FilterMode.Point };
                try
                {
                    sprite.SetPixels(unlit);
                    sprite.Apply();
                    for (int k = 0; k <= settings.dayKeys.Length; k++)
                    {
                        float hour = k == settings.dayKeys.Length ? 23 : settings.dayKeys[k].hour;
                        renderer.SetHour(hour);
                        if (!renderer.BindColorVolume()) throw new System.InvalidOperationException("场景色体未绑定");
                        material.SetFloat("_DayExposure", renderer.DayExposure);
                        material.SetVector("_AmbientGain", HeightLightRenderer.AmbientGain(renderer.CurrentSkyTint));
                        Graphics.Blit(sprite, target, material, pass);
                        RenderTexture.active = target;
                        read.ReadPixels(new Rect(0,0,read.width,read.height), 0,0);
                        var expected = read.GetPixels();
                        renderer.BindSurge(sea);
                        sea.SetTexture("_Receivers", Texture2D.blackTexture);
                        sea.SetFloat("_WeatherDifference", 0);
                        DrawSample(renderer, sea, Texture2D.blackTexture, target, true);
                        RenderTexture.active = target;
                        read.ReadPixels(new Rect(0,0,read.width,read.height), 0,0);
                        var actual = read.GetPixels();
                        for (int i = 0; i < actual.Length; i++)
                            if (Error(actual[i], expected[i]) > .00001f)
                                throw new System.InvalidOperationException($"海浪与场景染色不一致 {hour}h {i} {actual[i]:F4}/{expected[i]:F4}");
                    }
                }
                finally { Object.DestroyImmediate(sprite); }
                material.SetFloat("_DayExposure", 1);

                var key = settings.dayKeys[0];
                Color targetColor = new Color(.32f, .52f, .46f);
                key.matches[0] = new HeightLightSettings.ColorMatch
                    { source = blue.gamma, target = targetColor, radius = .16f };
                var edited = Sample(0);
                if (Error(edited.water, targetColor.linear) > .0001f || Error(edited.bridge, midnight.bridge) > .00001f)
                    throw new System.InvalidOperationException($"色体控制点映射或作用范围异常 {edited.water:F4}");
                var copy = JsonUtility.FromJson<HeightLightSettings>(JsonUtility.ToJson(settings));
                if (copy.dayKeys[0].matches[0].target != targetColor ||
                    copy.dayKeys[0].matches[0].automatic || copy.colorVolumeStrength != 1)
                    throw new System.InvalidOperationException("色体配对读写不一致");
                Color32 gold = new Color32(255,225,0,255);
                if (HeightLightPreview.AppendColors(ref copy.dayKeys[0], new[] { gold, gold, gold, gold }) != 1 ||
                    copy.dayKeys[0].matches[0].target != targetColor)
                    throw new System.InvalidOperationException("补充原色覆盖了手动配对");
                settings.colorVolumeStrength = 0;
                if (renderer.BindColorVolume()) throw new System.InvalidOperationException("关闭色体后仍在查表");
            }
            finally { Object.DestroyImmediate(tile); }
        }

        private static void CheckWaterLight(HeightLightRenderer renderer, RenderTexture target, Texture2D read,
            Material sea, Rect rect)
        {
            var m = renderer.material;
            void Read(Texture texture)
            {
                if (texture != target) Graphics.Blit(texture, target);
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            }

            // Exercise the camera order, including the no-LUT fallback and the
            // transition back to the same cached dry town after the event.
            using var cmd = new CommandBuffer();
            sea.SetVector("_Surge", new Vector4(rect.center.y, .5f, .4f, 0));
            renderer.Render(rect, target.width, target.height, sea);
            Read(m.GetTexture("_Receivers"));
            int water = 0, foam = 0, dry = 0;
            foreach (var c in read.GetPixels())
            {
                if (c.b >= 0) dry++;
                else if (c.b < -1) foam++;
                else if (c.r > 0) water++;
            }
            if (water == 0 || foam == 0 || dry == 0)
                throw new System.InvalidOperationException($"海面受光数据缺失 water={water} foam={foam} dry={dry}");
            Graphics.Blit(Texture2D.blackTexture, target);
            HeightLightRenderer.PaintSurge(cmd, target, sea);
            renderer.Composite(cmd, target);
            HeightLightRenderer.ReflectSurge(cmd, target, target.descriptor, sea);
            Graphics.ExecuteCommandBuffer(cmd);
            Read(target);
            if (!(read.GetPixel(96, 2).g > 0)) throw new System.InvalidOperationException("夜间海面未合成");
            renderer.Render(rect, target.width, target.height);
            if (m.GetTexture("_Receivers") != renderer.surfaces || m.GetFloat("_HasSurge") != 0)
                throw new System.InvalidOperationException("退水后仍使用海面高度");
            Read(m.GetTexture("_MapMask"));
            int stream = 0, land = 0;
            foreach (var c in read.GetPixels())
                if (c.r > .5f) { if (c.g > .5f) stream++; else land++; }
            if (m.GetFloat("_HasCreek") == 0 || stream == 0 || land == 0)
                throw new System.InvalidOperationException($"地图缺少溪流或陆地 stream={stream} land={land}");

            // Five equal strips under a fully blocked light. Only sea, foam and
            // open creek should receive it. The bridge shares the creek tile.
            var receivers = new Texture2D(5, 1, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point };
            var tiles = new Texture2D(5, 1, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
            try
            {
                receivers.SetPixels(new[] { new Color(.1f,0,-1,0), new Color(.1f,0,-2,0),
                    Color.clear, new Color(.2f,0,0,1), Color.clear });
                tiles.SetPixels(new[] { Color.black, Color.black, Color.white, Color.white, Color.red });
                receivers.Apply();
                tiles.Apply();
                m.SetTexture("_Receivers", receivers);
                m.SetTexture("_Normals", Texture2D.normalTexture);
                m.SetTexture("_MapMask", tiles);
                m.SetVector("_MapUV", new Vector4(0,0,1,1));
                m.SetFloat("_HasSurge", 1);
                m.SetVector("_FloodProfile", Vector4.zero);
                m.SetVector("_RayCloud", Vector4.zero);
                m.SetVector("_Sun", new Vector4(0,0,1,1));
                m.SetVector("_Control", new Vector4(1,0,2,1));
                m.SetTexture("_ShadowMask", Texture2D.blackTexture);
                void Check(string light)
                {
                    Read(target);
                    for (int i = 0; i < 5; i++)
                    {
                        float v = read.GetPixel((2*i + 1) * target.width / 10, target.height / 2).r;
                        if (!(i < 3 ? v > .1f : v < .001f))
                            throw new System.InvalidOperationException($"{light} 水陆投影错误 strip={i} value={v}");
                    }
                }
                Graphics.Blit(renderer.heights, target, m, 0);
                Check("方向光");
                m.SetTexture("_TRPointHorizontal", Texture2D.blackTexture);
                m.SetTexture("_TRPointSource", Texture2D.whiteTexture);
                m.SetVector("_RayBounds", new Vector4(0,0,1,1));
                m.SetVector("_PointWindow", new Vector4(0,0,1,1));
                m.SetVector("_PointRect", new Vector4(.5f,.5f,.5f,.5f));
                m.SetVector("_PointLight", new Vector4(.5f,.5f,1,5));
                m.SetVector("_PointColor", Vector4.one);
                m.SetVector("_PointCore", Vector4.zero);
                m.SetFloat("_FogExtinction", 0);
                cmd.Clear();
                cmd.SetRenderTarget(target);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.DrawProcedural(Matrix4x4.identity, m, m.FindPass("pointSoft"), MeshTopology.Triangles, 6);
                Graphics.ExecuteCommandBuffer(cmd);
                Check("点光");
                Debug.Log($"[HeightWater] lighting water={water} foam={foam} creek={stream} land={land}");
            }
            finally
            {
                Object.DestroyImmediate(receivers);
                Object.DestroyImmediate(tiles);
            }
        }

        private static void CheckSurgeZoom()
        {
            const float start = 1.71f, aspect = 16f / 9;
            foreach (float end in new[] { 8.6f, 10.2f / aspect })
            {
                var approach = new HeightLightRenderer.SurgeZoom(start, end, aspect, false);
                var follow = new HeightLightRenderer.SurgeZoom(start, end, aspect, true);
                if (approach.Size(start, out float middle) != start || middle <= start || middle >= end)
                    throw new System.InvalidOperationException("海浪到达前的预热档位错误");
                for (int i = 1; i <= 114; i++)
                {
                    float size = Mathf.SmoothStep(start, end, i / 114f);
                    float active = follow.Size(size, out float next);
                    if (active != (size <= middle ? middle : end) || next != (size <= middle ? end : 0))
                        throw new System.InvalidOperationException($"海啸缩放出现额外档位 frame={i}");
                }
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
