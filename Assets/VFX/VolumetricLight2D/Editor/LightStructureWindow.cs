using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace TidalResonance.Editor
{
    internal sealed class LightStructureWindow : EditorWindow
    {
        private static readonly string[] Types = { "双坡屋顶", "树冠", "岩石", "直立角色" };
        private static readonly Color[] Colors = { new Color(.2f,.65f,1), new Color(1,.28f,.23f),
            new Color(1,.78f,.2f), new Color(.35f,1,.65f) };
        [SerializeField] private Object source;
        [SerializeField] private StructureLines lines;
        [SerializeField] private string key;
        private RoofSilhouette image;
        private Texture2D art, debug;
        private readonly Stack<string> history = new Stack<string>();
        private int active, node = -1, handle, channel;
        private bool dragging;
        private string warning;
        private bool levelMode;
        private int groupIndex, segmentIndex = -1;
        private Vector2 dragStart;
        private LevelSegment pending;
        private string levelHint;

        private void ResetSelection()
        {
            lines.levels ??= new List<HeightGroup>();
            active = 0; node = -1; dragging = false;
            groupIndex = 0; segmentIndex = -1; levelHint = null;
            if (lines.shape != LightShape.Roof) levelMode = false;
        }

        [MenuItem("Tools/Tidal Resonance/光影结构线")]
        internal static void Open()
        {
            var window = GetWindow<LightStructureWindow>("光影结构线");
            window.minSize = new Vector2(530, 540);
            window.Show();
            if (!window.hasUnsavedChanges) window.Load(Selection.activeObject);
        }

        private void OnEnable()
        {
            saveChangesMessage = "结构线尚未保存。保存后，同一素材的光影预览会更新。";
            if (source) EditorApplication.delayCall += Restore;
        }

        private void Restore()
        {
            if (this && source && !art) Load(source, true);
        }

        private void OnDisable()
        {
            EditorApplication.delayCall -= Restore;
            DestroyImmediate(art);
            DestroyImmediate(debug);
        }

        private static Object Resolve(Object value)
        {
            if (value is Sprite || value is Tilemap) return value;
            if (value is GameObject go)
            {
                var maps = go.GetComponentsInChildren<Tilemap>();
                if (maps.Length > 1) return null;
                if (maps.Length == 1) return maps[0];
                var renderer = go.GetComponentInChildren<SpriteRenderer>();
                if (renderer) return renderer.sprite;
            }
            return null;
        }

        private void Load(Object value, bool restore = false)
        {
            var resolved = Resolve(value);
            if (!resolved) { warning = "请选择 Sprite 子资源、场景精灵或只含一个 Tilemap 的建筑。"; return; }
            if (hasUnsavedChanges && !restore &&
                !EditorUtility.DisplayDialog("切换素材", "放弃当前未保存的结构线？", "切换", "取消")) return;
            var map = resolved as Tilemap;
            var sprite = resolved as Sprite;
            Bounds bounds = default;
            if (map && !RoofSilhouette.MapBounds(map, out bounds))
            { warning = "Tilemap 为空或范围超过 10 万格。"; return; }
            if (sprite) bounds = sprite.bounds;
            string id = map ? LightStructure.Key(map) : LightStructure.Key(sprite);
            if (id == null) { warning = "素材没有稳定的资源标识，请先导入素材。"; return; }
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath);
            if (!shader || !shader.isSupported) { warning = "光影预览 Shader 不可用。"; return; }
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            RoofSilhouette next;
            try { next = RoofSilhouette.Capture(map, bounds, material, sprite); }
            finally { DestroyImmediate(material); }
            if (next == null) { warning = "未找到有效的可见像素。"; return; }

            bool keep = restore && id == key && lines != null;
            source = resolved; image = next; key = id;
            if (!keep)
            {
                var saved = LightStructure.Read(key);
                var shape = map ? LightShape.Roof : LightShape.Rock;
                if (!map && value is GameObject obj)
                {
                    var classified = HeightLightPreview.Classify(obj.GetComponentInChildren<SpriteRenderer>());
                    if (classified != LightShape.Ignore) shape = classified;
                }
                lines = saved == null ? RoofTrace.Estimate(image, shape)
                    : JsonUtility.FromJson<StructureLines>(JsonUtility.ToJson(saved));
                hasUnsavedChanges = false;
            }
            warning = null;
            ResetSelection();
            history.Clear();
            DestroyImmediate(art);
            art = Texture(image.Pixels);
            UpdateDebug();
            Repaint();
        }

        public override void SaveChanges()
        {
            if (!source || image == null)
            {
                warning = "请重新选择有效的素材。";
                return;
            }
            if ((source is Tilemap map && (!RoofSilhouette.MapBounds(map, out _) || key != LightStructure.Key(map))) ||
                (source is Sprite sprite && key != LightStructure.Key(sprite)))
            {
                warning = "素材或瓦片图案已改变。请重新读取选中对象，避免覆盖其他图案的结构线。";
                return;
            }
            LightStructure.Write(key, source.name, lines);
            warning = null;
            base.SaveChanges();
        }

        private void Record()
        {
            history.Push(JsonUtility.ToJson(lines));
            hasUnsavedChanges = true;
        }

        private Texture2D Texture(Color32[] data)
        {
            var result = new Texture2D(image.W, image.H, TextureFormat.RGBA32, false)
                { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            var pixels = new Color32[data.Length];
            for (int row = 0; row < image.H; row++)
                System.Array.Copy(data, row * image.W, pixels, (image.H - 1 - row) * image.W, image.W);
            result.SetPixels32(pixels);
            result.Apply();
            return result;
        }

        private void UpdateDebug()
        {
            DestroyImmediate(debug);
            if (channel == 0) return;
            var volume = new SpriteVolume(image, lines, .85f, .3f);
            var pixels = new Color32[volume.Data.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                if (!image.Has(i)) continue;
                var s = volume.Data[i];
                var direction = s.normal;
                direction.z /= lines.height;
                var n = direction.normalized * .5f + Vector3.one * .5f;
                float z = s.z / Mathf.Max(.001f, volume.Peak);
                if (channel == 3) z = Mathf.InverseLerp(volume.MinDepth, volume.MaxDepth, s.front);
                pixels[i] = channel == 2 ? new Color(n.x,n.y,n.z) : new Color(z,z,z);
            }
            debug = Texture(pixels);
        }

        private RoofBand Selected => active > 0 && active <= lines.roofs.Count ? lines.roofs[active - 1] : null;

        private void OnGUI()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            var asset = EditorGUILayout.ObjectField("Sprite 或建筑 Tilemap", source, typeof(Object), true);
            if (EditorGUI.EndChangeCheck()) Load(asset);
            if (GUILayout.Button("读取选中对象", GUILayout.Width(104))) Load(Selection.activeObject);
            EditorGUILayout.EndHorizontal();
            if (warning != null) EditorGUILayout.HelpBox(warning, MessageType.Warning);
            else if (art && source) EditorGUILayout.LabelField($"{source.name}   {image.W} × {image.H}    " +
                (source is Tilemap ? "同图案 Tilemap 共享" : "同一 Sprite 共享") +
                (channel == 3 ? "    ·    纵深黑远白近" : "") + (hasUnsavedChanges ? "    ·    未保存" : ""), EditorStyles.miniLabel);
            if (!art || image == null) return;

            EditorGUILayout.BeginHorizontal();
            int type = EditorGUILayout.Popup((int)lines.shape - 1, Types, GUILayout.Width(112));
            bool reset = GUILayout.Button("重新估算");
            if (type != (int)lines.shape - 1 || reset)
            {
                Record();
                lines = RoofTrace.Estimate(image, (LightShape)(type + 1));
                ResetSelection(); UpdateDebug();
            }
            int mode = GUILayout.Toolbar(channel, new[] { "原画", "表面高度", "世界法线", "纵深" });
            if (mode != channel) { channel = mode; UpdateDebug(); }
            using (new EditorGUI.DisabledScope(history.Count == 0))
                if (GUILayout.Button("撤销"))
                {
                    lines = JsonUtility.FromJson<StructureLines>(history.Pop());
                    ResetSelection(); hasUnsavedChanges = true; UpdateDebug();
                }
            if (GUILayout.Button("保存并应用")) SaveChanges();
            EditorGUILayout.EndHorizontal();

            if (lines.shape == LightShape.Roof)
                levelMode = GUILayout.Toolbar(levelMode ? 1 : 0, new[] { "屋顶与接地", "等高约束" }) == 1;
            if (levelMode) DrawLevelTools();
            else DrawRoofTools();

            float scale = EditorGUILayout.Slider("高度倍率", lines.height, .25f, 2.5f);
            float thickness = EditorGUILayout.Slider("体积厚度倍率", lines.thickness, .1f, 2);
            if (scale != lines.height || thickness != lines.thickness)
            {
                Record(); lines.height = scale; lines.thickness = thickness; UpdateDebug();
            }
            if (!levelMode && Selected != null)
            {
                float setback = EditorGUILayout.Slider("屋顶向后偏移", Selected.setback, 0, .8f);
                if (setback != Selected.setback) { Record(); Selected.setback = setback; UpdateDebug(); }
            }
            if (!levelMode)
                EditorGUILayout.LabelField(Selected != null && Selected.rise > 0
                    ? "横向屋面上边为屋脊，下边为屋檐。拖动端点可以修正屋面范围。"
                    : "选择线组后拖动控制点。屋顶上边为远端，下边为屋檐，竖线为屋脊。", EditorStyles.miniLabel);
            var area = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            float zoom = Mathf.Min((area.width - 24) / image.W, (area.height - 24) / image.H);
            if (zoom <= 0) return;
            var rect = new Rect(Vector2.zero, new Vector2(image.W, image.H) * zoom) { center = area.center };
            EditorGUI.DrawRect(area, new Color(.09f,.10f,.12f));
            GUI.DrawTexture(rect, channel == 0 ? art : debug);
            if (levelMode) DrawLevelLines(rect);
            else DrawLines(rect);
        }

        private void DrawRoofTools()
        {
            EditorGUILayout.BeginHorizontal();
            var labels = new string[lines.roofs.Count + 1];
            labels[0] = "接地线";
            for (int i = 1; i < labels.Length; i++) labels[i] = "屋顶 " + i;
            int choice = EditorGUILayout.Popup(active, labels, GUILayout.Width(100));
            if (choice != active) { active = choice; node = -1; }
            if (lines.shape == LightShape.Roof && GUILayout.Button("添加屋顶"))
            {
                Record();
                lines.roofs.Add(new RoofBand { peak = 1, knots = new List<Vector3> {
                    new Vector3(.2f,.3f,.55f), new Vector3(.5f,.1f,.35f), new Vector3(.8f,.3f,.55f) } });
                active = lines.roofs.Count; node = -1; UpdateDebug();
            }
            if (Selected != null && GUILayout.Button("移除屋顶"))
            {
                Record(); lines.roofs.RemoveAt(active - 1); active = 0; node = -1; UpdateDebug();
            }
            int count = Selected?.knots.Count ?? lines.ground.Count;
            using (new EditorGUI.DisabledScope(node < 0 || node + 1 >= count))
                if (GUILayout.Button("向右插点")) EditNode(true);
            using (new EditorGUI.DisabledScope(node <= 0 || node + 1 >= count || Selected?.peak == node))
                if (GUILayout.Button("删除点")) EditNode(false);
            EditorGUILayout.EndHorizontal();
        }

        private HeightGroup Group => groupIndex < lines.levels.Count ? lines.levels[groupIndex] : null;

        private void DrawLevelTools()
        {
            var labels = new string[lines.levels.Count + 1];
            for (int i = 0; i < lines.levels.Count; i++)
                labels[i] = $"H{i + 1}  ·  {lines.levels[i].segments.Count} 段";
            labels[lines.levels.Count] = "+ 新等高组";
            EditorGUILayout.BeginHorizontal();
            int choice = EditorGUILayout.Popup(groupIndex, labels);
            if (choice != groupIndex) { groupIndex = choice; segmentIndex = -1; levelHint = null; }
            using (new EditorGUI.DisabledScope(segmentIndex < 0))
                if (GUILayout.Button("删除线段", GUILayout.Width(88))) RemoveLevel(false);
            using (new EditorGUI.DisabledScope(Group == null))
                if (GUILayout.Button("删除整组", GUILayout.Width(88))) RemoveLevel(true);
            EditorGUILayout.EndHorizontal();

            var group = Group;
            using (new EditorGUI.DisabledScope(group == null))
            {
                EditorGUI.BeginChangeCheck();
                float height = EditorGUILayout.Slider("组高度（原图像素）", (group?.height ?? 0) * image.H, 0, image.H);
                if (EditorGUI.EndChangeCheck() && group != null)
                {
                    Record();
                    group.height = height / image.H;
                    UpdateDebug();
                }
            }
            string info = "横拖空白处添加水平段，首段初始化组高度。拖线移动，拖端点调整宽度。";
            if (segmentIndex >= 0)
            {
                int delta = group.segments[segmentIndex].Row(image.H) - group.segments[0].Row(image.H);
                string depth = delta == 0 ? "与首段同深" : $"比首段向{(delta > 0 ? "前" : "后")} {Mathf.Abs(delta)} px";
                info = $"H{groupIndex + 1} 第 {segmentIndex + 1} 段 · {depth}。横拖空白处继续添加同组线段。";
            }
            EditorGUILayout.LabelField(levelHint ?? info, EditorStyles.miniLabel);
        }

        private void RemoveLevel(bool whole)
        {
            Record();
            if (!whole) Group.segments.RemoveAt(segmentIndex);
            if (whole || Group.segments.Count == 0)
            {
                lines.levels.RemoveAt(groupIndex);
                groupIndex = Mathf.Max(0, Mathf.Min(groupIndex, lines.levels.Count - 1));
            }
            segmentIndex = -1;
            levelHint = null;
            UpdateDebug();
        }

        private void CommitSegment(LevelSegment line)
        {
            int row = line.Row(image.H), sample = -1;
            float center = (line.left + line.right) * .5f * image.W;
            for (int x = image.Left; x <= image.Right; x++)
            {
                if (!line.Covers((x + .5f) / image.W) || row >= image.Last[x] || !image.Has(row * image.W + x)) continue;
                if (sample < 0 || Mathf.Abs(x + .5f - center) < Mathf.Abs(sample + .5f - center)) sample = x;
            }
            if (sample < 0)
            {
                levelHint = "线段需穿过接地像素上方的可见区域。";
                return;
            }
            foreach (var other in lines.levels)
            {
                for (int i = 0; i < other.segments.Count; i++)
                {
                    if (other == Group && i == segmentIndex) continue;
                    var s = other.segments[i];
                    if (row == s.Row(image.H) && line.left < s.right && line.right > s.left)
                    {
                        levelHint = "同一行已有重叠线段，请调整位置或宽度。";
                        return;
                    }
                }
            }
            Record();
            if (Group == null)
            {
                var volume = new SpriteVolume(image, lines, .85f, .3f);
                lines.levels.Add(new HeightGroup { height = volume.Data[row * image.W + sample].z / image.H });
            }
            if (segmentIndex < 0)
            {
                segmentIndex = Group.segments.Count;
                Group.segments.Add(line);
            }
            else Group.segments[segmentIndex] = line;
            levelHint = null;
            UpdateDebug();
        }

        private void DrawLevelLines(Rect rect)
        {
            var e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            bool held = GUIUtility.hotControl == id;
            int hitGroup = -1, hit = -1, edge = 0;
            float nearest = 7;
            void Draw(LevelSegment s, Color color, bool selected)
            {
                float x = rect.x + rect.width * s.left, y = rect.y + rect.height * s.y;
                float w = rect.width * (s.right - s.left);
                EditorGUI.DrawRect(new Rect(x - 1, y - 2, w + 2, 5), new Color(0, 0, 0, .65f));
                EditorGUI.DrawRect(new Rect(x, y - 1, w, 3), color);
                if (!selected) return;
                EditorGUI.DrawRect(new Rect(x - 4, y - 4, 8, 8), Color.white);
                EditorGUI.DrawRect(new Rect(x + w - 4, y - 4, 8, 8), Color.white);
            }
            Vector2 pos = Rect.PointToNormalized(rect, e.mousePosition);
            for (int k = 0; k < lines.levels.Count; k++)
            {
                var segments = lines.levels[k].segments;
                for (int j = 0; j < segments.Count; j++)
                {
                    var s = segments[j];
                    bool selected = groupIndex == k && segmentIndex == j;
                    if (held && selected) continue;
                    Draw(s, k == groupIndex ? Color.yellow : Colors[k % Colors.Length], selected);
                    float d = Mathf.Abs(pos.y - s.y) * rect.height;
                    float left = (pos.x - s.left) * rect.width, right = (s.right - pos.x) * rect.width;
                    if (d >= nearest || left < -6 || right < -6) continue;
                    hit = j; hitGroup = k; nearest = d;
                    edge = Mathf.Min(left, right) > 6 ? 0 : left < right ? -1 : 1;
                }
            }
            if (held) Draw(pending, Color.yellow, true);
            EditorGUIUtility.AddCursorRect(rect, hit < 0 ? MouseCursor.ArrowPlus :
                edge == 0 ? MouseCursor.MoveArrow : MouseCursor.ResizeHorizontal);
            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition))
            {
                GUIUtility.hotControl = id;
                levelHint = null;
                if (hit >= 0) groupIndex = hitGroup;
                segmentIndex = hit; handle = edge; dragStart = pos;
                pending = hit >= 0 ? Group.segments[hit] : new LevelSegment { left = pos.x, right = pos.x, y = pos.y };
                dragging = false;
            }
            else if (!held) return;
            else if (e.type == EventType.MouseDrag)
            {
                dragging = true;
                if (segmentIndex < 0)
                {
                    pending.left = Mathf.Min(pos.x, dragStart.x);
                    pending.right = Mathf.Max(pos.x, dragStart.x);
                }
                else
                {
                    pending = Group.segments[segmentIndex];
                    var delta = pos - dragStart;
                    if (handle < 0) pending.left = Mathf.Clamp(pending.left + delta.x, 0, pending.right);
                    else if (handle > 0) pending.right = Mathf.Clamp(pending.right + delta.x, pending.left, 1);
                    else
                    {
                        float dx = Mathf.Clamp(delta.x, -pending.left, 1 - pending.right);
                        pending.left += dx;
                        pending.right += dx;
                        pending.y = Mathf.Clamp01(pending.y + delta.y);
                    }
                }
            }
            else if (e.type == EventType.MouseUp || (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape))
            {
                GUIUtility.hotControl = 0;
                if (dragging && e.type == EventType.MouseUp) CommitSegment(pending);
                dragging = false;
            }
            else return;
            e.Use();
            Repaint();
        }

        private void EditNode(bool add)
        {
            Record();
            var roof = Selected;
            if (roof == null)
            {
                var points = lines.ground;
                if (add) points.Insert(node + 1, (points[node] + points[node + 1]) * .5f);
                else points.RemoveAt(node);
            }
            else
            {
                var points = roof.knots;
                if (add) points.Insert(node + 1, (points[node] + points[node + 1]) * .5f);
                else points.RemoveAt(node);
                if (node < roof.peak) roof.peak += add ? 1 : -1;
            }
            node = add ? node + 1 : -1;
            UpdateDebug();
        }

        private void DrawLines(Rect rect)
        {
            Vector2 Point(float x, float y) => rect.position + Vector2.Scale(rect.size, new Vector2(x,y));
            var e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            int hit = -1, edge = 0;
            float best = 81;
            void Dot(Vector2 p, int index, int side)
            {
                var box = new Rect(p.x - 4, p.y - 4, 8, 8);
                EditorGUI.DrawRect(box, node == index ? Color.yellow : Color.white);
                EditorGUIUtility.AddCursorRect(box, MouseCursor.MoveArrow);
                float d = (e.mousePosition - p).sqrMagnitude;
                if (d >= best) return;
                best = d; hit = index; edge = side;
            }
            Color previous = Handles.color;
            Handles.color = Color.yellow;
            for (int j = 0; j < lines.ground.Count; j++)
            {
                var p = lines.ground[j];
                if (j > 0)
                {
                    var q = lines.ground[j - 1];
                    Handles.DrawLine(Point(q.x,q.y), Point(p.x,p.y), 2);
                }
                if (active == 0) Dot(Point(p.x,p.y), j, 0);
            }
            for (int k = 0; k < lines.roofs.Count; k++)
            {
                var roof = lines.roofs[k];
                Handles.color = Colors[k % Colors.Length];
                for (int j = 0; j < roof.knots.Count; j++)
                {
                    var p = roof.knots[j];
                    var top = Point(p.x,p.y);
                    var end = Point(p.x,p.z);
                    if (j == 0 || j == roof.peak || j == roof.knots.Count - 1) Handles.DrawLine(top, end, 2);
                    if (j > 0)
                    {
                        var q = roof.knots[j - 1];
                        Handles.DrawLine(Point(q.x,q.y), top, 2);
                        Handles.DrawLine(Point(q.x,q.z), end, 2);
                    }
                    if (k + 1 == active) { Dot(top,j,0); Dot(end,j,1); }
                }
            }
            Handles.color = previous;
            if (e.type == EventType.MouseDown && hit >= 0 && e.button == 0)
            {
                GUIUtility.hotControl = id;
                node = hit; handle = edge; dragging = false;
                e.Use(); Repaint();
            }
            if (GUIUtility.hotControl != id) return;
            if (e.type == EventType.MouseUp)
            {
                GUIUtility.hotControl = 0;
                if (dragging) UpdateDebug();
                dragging = false;
                e.Use(); Repaint();
            }
            else if (e.type == EventType.MouseDrag && node >= 0)
            {
                if (!dragging) Record();
                dragging = true;
                Vector2 v = Rect.PointToNormalized(rect,e.mousePosition);
                if (Selected == null)
                {
                    var pts = lines.ground;
                    v.x = node == 0 ? 0 : node == pts.Count - 1 ? 1 :
                        Mathf.Clamp(v.x, pts[node-1].x + .0001f, pts[node+1].x - .0001f);
                    pts[node] = v;
                }
                else
                {
                    var pts = Selected.knots;
                    Vector3 p = pts[node];
                    p.x = Mathf.Clamp(v.x, node == 0 ? 0 : pts[node-1].x + .0001f,
                        node == pts.Count-1 ? 1 : pts[node+1].x - .0001f);
                    if (handle == 0) p.y = Mathf.Min(v.y, p.z - .0001f);
                    else p.z = Mathf.Max(v.y, p.y + .0001f);
                    pts[node] = p;
                }
                e.Use(); Repaint();
            }
        }
    }
}
