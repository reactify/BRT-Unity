namespace BRT.Editor
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Linq;
    using UnityEditor;
    using UnityEngine;

    /// <summary>
    /// Inspector for BRT configurations: an outline of the graph (each listener, its paths and the
    /// environments feeding them), one line per item, and the settings of the item selected in it.
    /// Rooms are edited in the environments that use them.
    /// </summary>
    [CustomEditor(typeof(BRTConfiguration))]
    public class BRTConfigurationEditor : UnityEditor.Editor
    {
        private const float RowHeight = 20;

        // Issue levels, from none to worst
        private const int Ok = 0, Info = 1, Warning = 2, Error = 3;

        private enum Kind { None, Listener, Path, Environment }

        // An item of the outline, by its indices in the configuration.
        private struct Node : IEquatable<Node>
        {
            public Kind kind;
            public int listener, path, environment;

            public static Node ForListener(int l) => new Node { kind = Kind.Listener, listener = l };
            public static Node ForPath(int l, int p) => new Node { kind = Kind.Path, listener = l, path = p };
            public static Node ForEnvironment(int l, int p, int e) => new Node { kind = Kind.Environment, listener = l, path = p, environment = e };

            public int Index => kind switch
            {
                Kind.Listener => listener,
                Kind.Path => path,
                Kind.Environment => environment,
                _ => -1
            };

            public Node WithIndex(int i) => kind switch
            {
                Kind.Listener => ForListener(i),
                Kind.Path => ForPath(listener, i),
                Kind.Environment => ForEnvironment(listener, path, i),
                _ => this
            };

            public bool Equals(Node o) => kind == o.kind && listener == o.listener && path == o.path && environment == o.environment;
            public override bool Equals(object o) => o is Node n && Equals(n);
            public override int GetHashCode() => HashCode.Combine(kind, listener, path, environment);
        }

        // What's wrong with an item: the worst level, and the messages.
        private class Issues
        {
            public int level;
            public readonly List<string> messages = new List<string>();

            public void Add(int itemLevel, string message)
            {
                level = Math.Max(level, itemLevel);
                messages.Add(message);
            }
        }

        private SerializedProperty listeners;
        private SerializedProperty activeListener;
        private SerializedProperty rooms;

        private Node selection;
        private readonly Dictionary<Node, Issues> issues = new Dictionary<Node, Issues>();
        private readonly List<(int level, string message)> summary = new List<(int, string)>();

        // Adding, removing and reordering change the configuration object directly, after the
        // serialized properties have been applied, so they run at the end of OnInspectorGUI.
        private readonly List<Action<BRTConfiguration>> pendingEdits = new List<Action<BRTConfiguration>>();

        private BRTConfiguration Config => (BRTConfiguration)target;

        private string SelectionKey => $"BRT.ConfigurationEditor.Selection.{target.GetInstanceID()}";

        private void OnEnable()
        {
            // Convert configurations saved in an older format, and list versions of files added since.
            bool oldFormat = Config.HasOldModels || Config.FileSelections().Any(f => f.selection.asset == null && !string.IsNullOrEmpty(f.selection.oldName));
            if (Config.Upgrade())
            {
                EditorUtility.SetDirty(Config);
                if (oldFormat)
                    Debug.Log($"[BRT] Converted '{Config.name}' to the current configuration format. Save the project to keep the change.", Config);
            }

            listeners = serializedObject.FindProperty("listeners");
            activeListener = serializedObject.FindProperty("activeListener");
            rooms = serializedObject.FindProperty("rooms");

            var saved = SessionState.GetString(SelectionKey, "").Split(',');
            if (saved.Length == 4 && saved.All(v => int.TryParse(v, out _)))
            {
                var v = saved.Select(int.Parse).ToArray();
                selection = new Node { kind = (Kind)v[0], listener = v[1], path = v[2], environment = v[3] };
            }
        }

        public override void OnInspectorGUI()
        {
            // Structural edits change which controls are drawn, so they're applied only before a
            // layout pass. Applied after one, the repaint that follows would draw controls the
            // layout didn't count.
            if (pendingEdits.Count > 0 && Event.current.type == EventType.Layout)
            {
                serializedObject.ApplyModifiedProperties();
                Undo.RecordObject(Config, "Edit BRT configuration");
                foreach (var edit in pendingEdits.ToList())
                    edit(Config);
                pendingEdits.Clear();
                EditorUtility.SetDirty(Config);
            }

            serializedObject.Update();
            Analyse();
            KeepSelectionValid();

            DrawSummary();
            EditorGUILayout.Space(8);
            DrawOutline();
            EditorGUILayout.Space(12);
            DrawDetail();

            serializedObject.ApplyModifiedProperties();
        }

        // --------------------------------------------------------------------
        // Problems
        // --------------------------------------------------------------------

        // Finds what's wrong with each item: the configuration's problems, and how the files each
        // path uses will be loaded at the current output rate.
        private void Analyse()
        {
            issues.Clear();
            summary.Clear();
            var config = Config;

            foreach (var problem in BRTSystem.Validate(config))
            {
                int level = problem.severity == ProblemSeverity.Error ? Error : Warning;
                summary.Add((level, problem.message));
                foreach (var node in NodesFor(problem))
                    IssuesOf(node).Add(level, problem.message);
            }

            for (int l = 0; l < config.listeners.Count; l++)
            {
                var listener = config.listeners[l];
                if (listener?.paths == null) continue;

                for (int p = 0; p < listener.paths.Count; p++)
                {
                    var path = listener.paths[p];
                    if (path == null) continue;

                    foreach (var (type, file) in FilesUsed(path, listener))
                    {
                        var status = Plan(type, file);
                        int level = LevelOf(status);
                        if (level == Ok) continue;

                        IssuesOf(Node.ForPath(l, p)).Add(level, $"{TypeLabel(type)}: {status.message}");
                        if (level >= Warning)
                            summary.Add((level, $"{listener.name}/{path.name}, {TypeLabel(type)}: {status.message}"));
                    }
                }
            }

            summary.Sort((a, b) => b.level.CompareTo(a.level));
        }

        // The outline items a problem concerns.
        private IEnumerable<Node> NodesFor(ConfigurationProblem problem)
        {
            var config = Config;

            if (problem.room != null)
            {
                for (int l = 0; l < config.listeners.Count; l++)
                    for (int p = 0; p < (config.listeners[l]?.paths?.Count ?? 0); p++)
                        for (int e = 0; e < (config.listeners[l].paths[p]?.environments?.Count ?? 0); e++)
                            if (config.listeners[l].paths[p].environments[e]?.room == problem.room)
                                yield return Node.ForEnvironment(l, p, e);
                yield break;
            }

            if (problem.listener == null)
                yield break;

            for (int l = 0; l < config.listeners.Count; l++)
            {
                var listener = config.listeners[l];
                if (listener == null || listener.name != problem.listener) continue;
                if (problem.path == null) { yield return Node.ForListener(l); continue; }

                for (int p = 0; p < listener.paths.Count; p++)
                {
                    var path = listener.paths[p];
                    if (path == null || path.name != problem.path) continue;
                    if (problem.environment == null) { yield return Node.ForPath(l, p); continue; }

                    for (int e = 0; e < path.environments.Count; e++)
                        if (path.environments[e]?.name == problem.environment)
                            yield return Node.ForEnvironment(l, p, e);
                }
            }
        }

        private Issues IssuesOf(Node node)
        {
            if (!issues.TryGetValue(node, out var found))
                issues[node] = found = new Issues();
            return found;
        }

        private static IEnumerable<(BRTResourceType type, ResourceSelection file)> FilesUsed(RenderPath path, ListenerConfiguration listener)
        {
            if (path.UsesHRTF)
            {
                yield return (BRTResourceType.HRTF, path.HRTF(listener));
                if (path.nearField)
                    yield return (BRTResourceType.NFC, path.NearFieldFilter(listener));
            }
            else
            {
                yield return (BRTResourceType.BRIR, path.BRIR(listener));
            }
        }

        private static ResourceStatus Plan(BRTResourceType type, ResourceSelection selection) =>
            BRTSystem.PlanResource(type, selection, AudioSettings.outputSampleRate);

        private static int LevelOf(ResourceStatus status) => status.use switch
        {
            ResourceUse.Failed => Error,
            ResourceUse.Off => Warning,
            ResourceUse.Resampled => Info,
            _ => Ok
        };

        private void DrawSummary()
        {
            EditorGUILayout.LabelField(new GUIContent("Output sample rate", "Files are loaded for this rate. It's the output device's rate in Play mode."),
                new GUIContent($"{AudioSettings.outputSampleRate} Hz"));

            if (summary.Count == 0)
                return;

            bool errors = summary.Any(s => s.level == Error);
            EditorGUILayout.HelpBox(string.Join("\n", summary.Select(s => s.message)), errors ? MessageType.Error : MessageType.Warning);
        }

        // --------------------------------------------------------------------
        // Outline
        // --------------------------------------------------------------------

        private void DrawOutline()
        {
            var config = Config;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);

            if (config.listeners.Count == 0)
                EditorGUILayout.LabelField("No listeners. Add one to hear anything.", EditorStyles.miniLabel);

            for (int l = 0; l < config.listeners.Count; l++)
            {
                var listener = config.listeners[l];
                if (listener == null) continue;
                bool heard = config.listeners.Count > 1 && config.ActiveListener == listener;
                Row(Node.ForListener(l), 0, listener.name, heard ? "active" : "", bold: true, dimmed: false);

                for (int p = 0; p < listener.paths.Count; p++)
                {
                    var path = listener.paths[p];
                    if (path == null) continue;
                    Row(Node.ForPath(l, p), 1, path.name, Describe(path), bold: false, dimmed: !path.enabled);

                    // Environments are drawn as the path's inputs: sources reach the path through them.
                    for (int e = 0; e < path.environments.Count; e++)
                    {
                        var environment = path.environments[e];
                        if (environment == null) continue;
                        Row(Node.ForEnvironment(l, p, e), 2, environment.name, Describe(environment),
                            bold: false, dimmed: !environment.enabled || !path.enabled || !path.UsesHRTF);
                    }
                }
            }

            EditorGUILayout.EndVertical();
            DrawToolbar();
        }

        // One line of the outline: name, summary and issue icon. Click to select; right-click for a menu.
        private void Row(Node node, int depth, string name, string detail, bool bold, bool dimmed)
        {
            Styles.Init();
            var rect = GUILayoutUtility.GetRect(10, RowHeight, GUILayout.ExpandWidth(true));
            var e = Event.current;

            if (e.type == EventType.MouseDown && rect.Contains(e.mousePosition))
            {
                Select(node);
                GUI.FocusControl(null);
                if (e.button == 1)
                    ShowItemMenu(node, GUI.enabled);
                e.Use();
            }

            if (e.type != EventType.Repaint)
                return;

            if (node.Equals(selection))
                EditorGUI.DrawRect(rect, Styles.SelectedColor);

            const float iconWidth = 18;
            float nameColumn = Mathf.Clamp(rect.width * 0.32f, 100, 220);
            float x = rect.x + 4 + depth * 14;
            var nameRect = new Rect(x, rect.y, Mathf.Max(20, rect.x + nameColumn - x), rect.height);
            var detailRect = new Rect(rect.x + nameColumn + 6, rect.y, Mathf.Max(0, rect.width - nameColumn - iconWidth - 12), rect.height);
            var iconRect = new Rect(rect.xMax - iconWidth - 2, rect.y + 1, iconWidth, rect.height - 2);

            var color = GUI.color;
            if (dimmed)
                GUI.color = new Color(color.r, color.g, color.b, color.a * 0.5f);

            string prefix = depth == 2 ? "← " : "";
            GUI.Label(nameRect, prefix + (string.IsNullOrEmpty(name) ? "(no name)" : name), bold ? Styles.BoldName : Styles.Name);
            GUI.Label(detailRect, detail, Styles.Detail);
            GUI.color = color;

            if (issues.TryGetValue(node, out var found) && found.level > Ok)
                GUI.Label(iconRect, new GUIContent(Styles.Icon(found.level), string.Join("\n", found.messages)));
        }

        private void DrawToolbar()
        {
            bool editable = GUI.enabled;

            EditorGUILayout.BeginHorizontal();
            var addRect = GUILayoutUtility.GetRect(new GUIContent("Add"), EditorStyles.miniPullDown, GUILayout.Width(56));
            if (EditorGUI.DropdownButton(addRect, new GUIContent("Add"), FocusType.Passive, EditorStyles.miniPullDown))
                ShowAddMenu(addRect, editable);

            GUILayout.Space(8);
            using (new EditorGUI.DisabledScope(selection.kind == Kind.None))
            {
                if (GUILayout.Button("Duplicate", EditorStyles.miniButtonLeft))
                    Duplicate(selection);
                if (GUILayout.Button(new GUIContent("▲", "Move up"), EditorStyles.miniButtonMid, GUILayout.Width(24)))
                    Move(selection, -1);
                if (GUILayout.Button(new GUIContent("▼", "Move down"), EditorStyles.miniButtonMid, GUILayout.Width(24)))
                    Move(selection, +1);
                if (GUILayout.Button("Remove", EditorStyles.miniButtonRight))
                    Remove(selection);
            }

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        // Add: a listener, a path to the selected listener, an environment to the selected HRTF path.
        private void ShowAddMenu(Rect rect, bool editable)
        {
            var config = Config;
            var menu = new GenericMenu();
            Item(menu, "Listener", editable, AddListener);

            int l = selection.kind == Kind.Listener || selection.kind == Kind.Path || selection.kind == Kind.Environment
                ? selection.listener
                : config.listeners.Count > 0 ? 0 : -1;
            if (l >= 0)
                AddPathItems(menu, $"Path to '{config.listeners[l].name}'/", l, editable);

            if ((selection.kind == Kind.Path || selection.kind == Kind.Environment) && SelectedPath()?.UsesHRTF == true)
                AddEnvironmentItems(menu, $"Environment to '{SelectedPath().name}'/", selection.listener, selection.path, editable);
            else
                menu.AddDisabledItem(new GUIContent("Environment (select an HRTF path)"));

            menu.DropDown(rect);
        }

        private void ShowItemMenu(Node node, bool editable)
        {
            var config = Config;
            var menu = new GenericMenu();

            switch (node.kind)
            {
                case Kind.Listener:
                    AddPathItems(menu, "Add path/", node.listener, editable);
                    if (config.listeners.Count > 1 && config.ActiveListener != config.listeners[node.listener])
                        Item(menu, "Make active", editable, () => Edit(c => c.activeListener = c.listeners[node.listener].name));
                    break;
                case Kind.Path:
                    if (config.listeners[node.listener].paths[node.path].UsesHRTF)
                        AddEnvironmentItems(menu, "Add environment/", node.listener, node.path, editable);
                    break;
            }

            if (menu.GetItemCount() > 0)
                menu.AddSeparator("");
            Item(menu, "Duplicate", editable, () => Duplicate(node));
            Item(menu, "Move up", editable, () => Move(node, -1));
            Item(menu, "Move down", editable, () => Move(node, +1));
            menu.AddSeparator("");
            Item(menu, "Remove", editable, () => Remove(node));
            menu.ShowAsContext();
        }

        private void AddPathItems(GenericMenu menu, string prefix, int l, bool editable)
        {
            foreach (PathModel model in Enum.GetValues(typeof(PathModel)))
            {
                var m = model;
                Item(menu, prefix + ModelLabel(m), editable, () => AddPath(l, m));
            }
        }

        private void AddEnvironmentItems(GenericMenu menu, string prefix, int l, int p, bool editable)
        {
            foreach (EnvironmentType type in Enum.GetValues(typeof(EnvironmentType)))
            {
                var t = type;
                Item(menu, prefix + EnvironmentLabel(t), editable, () => AddEnvironment(l, p, t));
            }
        }

        private static void Item(GenericMenu menu, string label, bool enabled, GenericMenu.MenuFunction action)
        {
            if (enabled)
                menu.AddItem(new GUIContent(label), false, action);
            else
                menu.AddDisabledItem(new GUIContent(label));
        }

        // --------------------------------------------------------------------
        // Selection
        // --------------------------------------------------------------------

        private void Select(Node node)
        {
            selection = node;
            SessionState.SetString(SelectionKey, $"{(int)node.kind},{node.listener},{node.path},{node.environment}");
        }

        private bool Exists(Node node)
        {
            var config = Config;
            bool InRange(IList list, int i) => list != null && i >= 0 && i < list.Count && list[i] != null;

            switch (node.kind)
            {
                case Kind.Listener: return InRange(config.listeners, node.listener);
                case Kind.Path: return InRange(config.listeners, node.listener) && InRange(config.listeners[node.listener].paths, node.path);
                case Kind.Environment:
                    return InRange(config.listeners, node.listener) && InRange(config.listeners[node.listener].paths, node.path) &&
                           InRange(config.listeners[node.listener].paths[node.path].environments, node.environment);
                default: return false;
            }
        }

        // Selects something sensible if nothing is selected or the selected item has gone.
        private void KeepSelectionValid()
        {
            if (Exists(selection))
                return;

            var config = Config;
            int l = config.listeners.FindIndex(x => x != null);
            if (l >= 0)
                Select(config.listeners[l].paths.Count > 0 && config.listeners[l].paths[0] != null ? Node.ForPath(l, 0) : Node.ForListener(l));
            else
                Select(default);
        }

        private RenderPath SelectedPath() =>
            Exists(Node.ForPath(selection.listener, selection.path)) ? Config.listeners[selection.listener].paths[selection.path] : null;

        // --------------------------------------------------------------------
        // Structural edits
        // --------------------------------------------------------------------

        // Queues a change to the configuration's structure, applied before the next layout pass.
        private void Edit(Action<BRTConfiguration> edit)
        {
            pendingEdits.Add(edit);
            Repaint();
        }

        private void AddListener() => Edit(c =>
        {
            var listener = new ListenerConfiguration { name = UniqueName("Listener", c.listeners.Select(x => x?.name)) };
            var first = c.listeners.FirstOrDefault(x => x != null);
            if (first != null)
                listener.files = Clone(first.files);
            listener.paths.Add(new RenderPath());
            c.listeners.Add(listener);
            Select(Node.ForListener(c.listeners.Count - 1));
        });

        private void AddPath(int l, PathModel model) => Edit(c =>
        {
            var paths = c.listeners[l].paths;
            paths.Add(new RenderPath { model = model, name = UniqueName(model.UsesHRTF() ? "HRTF" : "BRIR", paths.Select(p => p?.name)) });
            Select(Node.ForPath(l, paths.Count - 1));
        });

        private void AddEnvironment(int l, int p, EnvironmentType type) => Edit(c =>
        {
            var environments = c.listeners[l].paths[p].environments;
            var environment = new PathEnvironment
            {
                type = type,
                name = UniqueName(DefaultName(type), environments.Select(e => e?.name)),
                // Only one environment should render the direct sound
                directPath = !environments.Any(e => e != null && e.enabled && e.directPath),
            };
            if (environment.UsesRoom)
                environment.room = SomeRoom(c);
            environments.Add(environment);
            Select(Node.ForEnvironment(l, p, environments.Count - 1));
        });

        // A room for an environment that needs one: the first existing room, since environments
        // added to a configuration are usually in the same space, or else a new one.
        private static string SomeRoom(BRTConfiguration c)
        {
            var existing = c.rooms.FirstOrDefault(r => r != null);
            return existing != null ? existing.name : NewRoom(c, null);
        }

        // Adds a room, a copy of another if given, and returns its name.
        private static string NewRoom(BRTConfiguration c, Room copyOf)
        {
            var room = copyOf != null ? Clone(copyOf) : new Room();
            room.name = UniqueName(copyOf?.name ?? "Room", c.rooms.Select(r => r?.name));
            c.rooms.Add(room);
            return room.name;
        }

        // Rooms are only reached through environments, so one no environment names anymore is
        // removed. Environments of any type count, so switching one to free field and back keeps its room.
        private static void RemoveUnusedRooms(BRTConfiguration c, IEnumerable<string> candidates)
        {
            var used = new HashSet<string>(c.listeners.Where(x => x != null).SelectMany(x => x.paths).Where(x => x != null)
                .SelectMany(x => x.environments).Where(x => x != null && !string.IsNullOrEmpty(x.room)).Select(x => x.room));
            foreach (var name in candidates.Where(n => !string.IsNullOrEmpty(n) && !used.Contains(n)).ToList())
                c.rooms.RemoveAll(r => r != null && r.name == name);
        }

        // The rooms named by the environments under a node.
        private static List<string> RoomsUnder(BRTConfiguration c, Node node)
        {
            IEnumerable<PathEnvironment> environments = node.kind switch
            {
                Kind.Listener => c.listeners[node.listener].paths.Where(x => x != null).SelectMany(x => x.environments),
                Kind.Path => c.listeners[node.listener].paths[node.path].environments,
                Kind.Environment => new[] { c.listeners[node.listener].paths[node.path].environments[node.environment] },
                _ => Enumerable.Empty<PathEnvironment>()
            };
            return environments.Where(x => x != null).Select(x => x.room).ToList();
        }

        private void Remove(Node node) => Edit(c =>
        {
            var list = ListOf(c, node);
            int i = node.Index;
            if (list == null || i < 0 || i >= list.Count)
                return;

            if (node.kind == Kind.Listener && c.listeners[i]?.name == c.activeListener)
                c.activeListener = "";

            var rooms = list[i] != null ? RoomsUnder(c, node) : new List<string>();
            list.RemoveAt(i);
            RemoveUnusedRooms(c, rooms);

            // Select the previous sibling, or the parent
            if (list.Count > 0)
                Select(node.WithIndex(Math.Max(0, i - 1)));
            else if (node.kind == Kind.Environment)
                Select(Node.ForPath(node.listener, node.path));
            else if (node.kind == Kind.Path)
                Select(Node.ForListener(node.listener));
            else
                Select(default);
        });

        private void Move(Node node, int offset) => Edit(c =>
        {
            var list = ListOf(c, node);
            int i = node.Index, j = i + offset;
            if (list == null || i < 0 || i >= list.Count || j < 0 || j >= list.Count)
                return;

            (list[i], list[j]) = (list[j], list[i]);
            Select(node.WithIndex(j));
        });

        private void Duplicate(Node node) => Edit(c =>
        {
            var list = ListOf(c, node);
            int i = node.Index;
            if (list == null || i < 0 || i >= list.Count || list[i] == null)
                return;

            var copy = JsonUtility.FromJson(JsonUtility.ToJson(list[i]), list[i].GetType());
            switch (copy)
            {
                case ListenerConfiguration listener: listener.name = UniqueName(listener.name, c.listeners.Select(x => x?.name)); break;
                case RenderPath path: path.name = UniqueName(path.name, c.listeners[node.listener].paths.Select(x => x?.name)); break;
                case PathEnvironment environment:
                    environment.name = UniqueName(environment.name, c.listeners[node.listener].paths[node.path].environments.Select(x => x?.name));
                    break;
            }

            list.Insert(i + 1, copy);
            Select(node.WithIndex(i + 1));
        });

        private static IList ListOf(BRTConfiguration c, Node node)
        {
            try
            {
                return node.kind switch
                {
                    Kind.Listener => c.listeners,
                    Kind.Path => c.listeners[node.listener].paths,
                    Kind.Environment => c.listeners[node.listener].paths[node.path].environments,
                    _ => null
                };
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        private static T Clone<T>(T value) => JsonUtility.FromJson<T>(JsonUtility.ToJson(value));

        // --------------------------------------------------------------------
        // Selected item
        // --------------------------------------------------------------------

        private void DrawDetail()
        {
            Separator();
            EditorGUILayout.Space(6);

            switch (selection.kind)
            {
                case Kind.Listener: DrawListener(selection.listener); break;
                case Kind.Path: DrawPath(selection.listener, selection.path); break;
                case Kind.Environment: DrawEnvironment(selection.listener, selection.path, selection.environment); break;
                default: EditorGUILayout.LabelField("Add a listener to start.", EditorStyles.miniLabel); break;
            }
        }

        private void DrawListener(int l)
        {
            var config = Config;
            var listener = config.listeners[l];
            var prop = listeners.GetArrayElementAtIndex(l);

            DetailHeader($"Listener '{listener.name}'", "BRT listener");

            var name = prop.FindPropertyRelative("name");
            string oldName = name.stringValue;
            EditorGUILayout.DelayedTextField(name, new GUIContent("Name"));
            if (name.stringValue != oldName && activeListener.stringValue == oldName)
                activeListener.stringValue = name.stringValue;

            if (config.listeners.Count > 1)
            {
                var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("Active", "The listener you hear. All of them are built."));
                if (config.ActiveListener == listener)
                    GUI.Label(rect, "Yes, this is the listener you hear");
                else if (GUI.Button(new Rect(rect.x, rect.y, 100, rect.height), "Make active", EditorStyles.miniButton))
                    activeListener.stringValue = listener.name;
            }

            // Only the files its paths use are shown.
            var paths = listener.paths.Where(p => p != null).ToList();
            bool hrtf = paths.Any(p => p.UsesHRTF && IsEmpty(p.fileOverrides?.HRTF));
            bool nearField = paths.Any(p => p.UsesHRTF && p.nearField && IsEmpty(p.fileOverrides?.nearFieldFilter));
            bool brir = paths.Any(p => p.UsesBRIR && IsEmpty(p.fileOverrides?.BRIR));

            EditorGUILayout.Space(10);
            SectionLabel("Files", "Used by every path of this listener that doesn't have its own.");
            if (!hrtf && !nearField && !brir)
                EditorGUILayout.LabelField(" ", "No path uses the listener's files.", EditorStyles.miniLabel);

            var files = prop.FindPropertyRelative("files");
            if (hrtf)
                DrawFile("HRTF", files.FindPropertyRelative("HRTF"), BRTResourceType.HRTF, null);
            if (nearField)
                DrawFile("Near-field filter", files.FindPropertyRelative("nearFieldFilter"), BRTResourceType.NFC, null);
            if (brir)
            {
                DrawFile("BRIR", files.FindPropertyRelative("BRIR"), BRTResourceType.BRIR, null);
                DrawWindow(files.FindPropertyRelative("BRIR"));
            }
        }

        private void DrawPath(int l, int p)
        {
            var listener = Config.listeners[l];
            var path = listener.paths[p];
            var prop = listeners.GetArrayElementAtIndex(l).FindPropertyRelative("paths").GetArrayElementAtIndex(p);

            DetailHeader($"Path '{path.name}'", "BRT listener model");
            EditorGUILayout.DelayedTextField(prop.FindPropertyRelative("name"), new GUIContent("Name"));

            // HRTF or BRIR is chosen when the path is added: they're different kinds of path (an
            // anechoic HRTF with environments, or a measured room), so only the processing changes.
            string kind = path.UsesHRTF ? "HRTF" : "BRIR";
            EditorGUILayout.LabelField(new GUIContent("Renders with", path.UsesHRTF
                    ? "Chosen when the path was added. To render with a BRIR, add a BRIR path to the listener."
                    : "Chosen when the path was added. To render with an HRTF, add an HRTF path to the listener."),
                new GUIContent(path.UsesHRTF ? "HRTF" : "BRIR: the measured room"));

            var model = prop.FindPropertyRelative("model");
            var models = path.UsesHRTF
                ? new[] { PathModel.DirectHRTF, PathModel.AmbisonicHRTF }
                : new[] { PathModel.DirectBRIR, PathModel.AmbisonicBRIR };
            model.intValue = EditorGUILayout.IntPopup(new GUIContent("Processing", $"How this path applies the {kind} to each source."), model.intValue,
                models.Select(m => new GUIContent(m == models[0] ? "Direct" : "Ambisonic", ModelTooltip(m))).ToArray(),
                models.Select(m => (int)m).ToArray());

            EditorGUILayout.PropertyField(prop.FindPropertyRelative("enabled"));
            EditorGUILayout.Slider(prop.FindPropertyRelative("gain"), 0f, 2f, new GUIContent("Gain"));

            EditorGUILayout.Space(4);
            var options = new List<(string, string, string)>
            {
                ("spatialization", "Spatialization", "Place each source at its direction. Off: sources are heard from the front."),
                ("interpolation", "Interpolation", "Interpolate between the measured directions."),
                ("distanceAttenuation", "Distance attenuation", "Sources get quieter with distance."),
            };
            if (path.UsesHRTF)
            {
                options.Add(("nearField", "Near field", "Correct for sources closer than the HRTF's measurement distance. Needs a near-field filter."));
                options.Add(("itd", "ITD", "Simulate the interaural time difference."));
                options.Add(("parallaxCorrection", "Parallax correction", "Correct the direction of sources closer than the measurement distance."));
            }
            Toggles(prop, options);

            EditorGUILayout.Space(10);
            SectionLabel("Files", "This path uses its listener's files unless you choose others here.");
            var own = prop.FindPropertyRelative("fileOverrides");
            if (path.UsesHRTF)
            {
                DrawFile("HRTF", own.FindPropertyRelative("HRTF"), BRTResourceType.HRTF, listener.files?.HRTF ?? new ResourceSelection());
                if (path.nearField)
                    DrawFile("Near-field filter", own.FindPropertyRelative("nearFieldFilter"), BRTResourceType.NFC,
                        listener.files?.nearFieldFilter ?? new ResourceSelection());
            }
            else
            {
                DrawFile("BRIR", own.FindPropertyRelative("BRIR"), BRTResourceType.BRIR, listener.files?.BRIR ?? new BRIRSelection());
                if (!IsEmpty(path.fileOverrides?.BRIR))
                    DrawWindow(own.FindPropertyRelative("BRIR"));
            }

            if (path.UsesHRTF)
            {
                EditorGUILayout.Space(10);
                SectionLabel("Environments", null);
                int count = path.environments.Count;
                EditorGUILayout.LabelField(" ", count == 0
                    ? "None: sources reach this path directly. Add one to put them in a room."
                    : $"Sources reach this path through {(count == 1 ? "the environment" : $"the {count} environments")} marked ← under it " +
                      "in the outline. They add the room; this path renders what they produce with its HRTF.",
                    EditorStyles.wordWrappedMiniLabel);

                var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent(" "));
                rect.width = Mathf.Min(rect.width, 140);
                if (EditorGUI.DropdownButton(rect, new GUIContent("Add environment"), FocusType.Passive, EditorStyles.miniPullDown))
                {
                    var menu = new GenericMenu();
                    AddEnvironmentItems(menu, "", l, p, GUI.enabled);
                    menu.DropDown(rect);
                }
            }
        }

        private void DrawEnvironment(int l, int p, int e)
        {
            var config = Config;
            var path = config.listeners[l].paths[p];
            var environment = path.environments[e];
            var prop = listeners.GetArrayElementAtIndex(l).FindPropertyRelative("paths").GetArrayElementAtIndex(p)
                .FindPropertyRelative("environments").GetArrayElementAtIndex(e);

            DetailHeader($"Environment '{environment.name}'", "BRT environment model");
            if (!path.UsesHRTF)
                EditorGUILayout.HelpBox($"'{path.name}' renders with a BRIR, so its environments are ignored. Only HRTF paths use environments.", MessageType.Warning);
            EditorGUILayout.LabelField(" ", $"Feeds path '{path.name}', which renders its direct sound and reflections with its HRTF.",
                EditorStyles.wordWrappedMiniLabel);

            EditorGUILayout.DelayedTextField(prop.FindPropertyRelative("name"), new GUIContent("Name"));

            var type = prop.FindPropertyRelative("type");
            var before = (EnvironmentType)type.intValue;
            var types = (EnvironmentType[])Enum.GetValues(typeof(EnvironmentType));
            type.intValue = EditorGUILayout.IntPopup(new GUIContent("Type"), type.intValue,
                types.Select(t => new GUIContent(EnvironmentLabel(t), EnvironmentTooltip(t))).ToArray(), types.Select(t => (int)t).ToArray());
            var current = (EnvironmentType)type.intValue;
            if (current != before)
                Edit(c =>
                {
                    var changed = c.listeners[l].paths[p].environments[e];
                    // A name that only said the old type now says the new one.
                    if (changed.name == DefaultName(before) || changed.name.StartsWith(DefaultName(before) + " "))
                        changed.name = UniqueName(DefaultName(current),
                            c.listeners[l].paths[p].environments.Where(x => x != changed).Select(x => x?.name));
                    if (changed.UsesRoom && c.FindRoom(changed.room) == null)
                        changed.room = SomeRoom(c);
                });

            EditorGUILayout.PropertyField(prop.FindPropertyRelative("enabled"));
            EditorGUILayout.Slider(prop.FindPropertyRelative("gain"), 0f, 2f, new GUIContent("Gain"));

            EditorGUILayout.Space(4);
            var options = new List<(string, string, string)>
            {
                ("directPath", "Direct sound", "Render the sound that reaches the listener directly. With several environments on a path, usually only one should."),
            };
            if (current != EnvironmentType.FreeField)
                options.Add(("reverbPath", "Reflections", "Render the room's reflections."));
            options.Add(("propagationDelay", "Propagation delay", "Delay sound by the time it takes to travel."));
            options.Add(("distanceAttenuation", "Distance attenuation", "Sources get quieter with distance."));
            Toggles(prop, options);

            if (environment.distanceAttenuation)
                EditorGUILayout.PropertyField(prop.FindPropertyRelative("distanceAttenuationDb"), new GUIContent("Attenuation (dB)",
                    "How much quieter a source gets each time its distance doubles. -6 dB follows the inverse square law."));

            if (current == EnvironmentType.SDN || current == EnvironmentType.ISM)
            {
                EditorGUILayout.Space(10);
                DrawRoom(l, p, e, environment.room);
            }
        }

        // The room an SDN or ISM environment simulates, edited in place. A room can be shared by
        // several environments (e.g. ISM early reflections and SDN reverb of the same space); a
        // change applies to all of them.
        private void DrawRoom(int l, int p, int e, string roomName)
        {
            var config = Config;
            int r = config.rooms.FindIndex(x => x != null && x.name == roomName);
            var others = UsersOf(roomName).Where(u => u != $"{config.listeners[l].name}/{config.listeners[l].paths[p].name}/" +
                                                            config.listeners[l].paths[p].environments[e].name).ToList();

            SectionLabel("Room", r < 0 ? null
                : others.Count == 0 ? "A shoebox room. Its size and walls set the reflections."
                : $"Shared with {string.Join(", ", others)}: changes apply there too.");

            // The room's name, with a menu beside it to use another room, a new one, or a copy to
            // change separately. Without a room, the menu takes the whole row.
            var row = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(),
                new GUIContent("Name", "The room's name. Environments naming the same room share its size and walls."));
            const float menuWidth = 22;
            var menuRect = r >= 0 ? new Rect(row.xMax - menuWidth, row.y, menuWidth, row.height) : row;
            string label = r >= 0 ? "" : string.IsNullOrEmpty(roomName) ? "None" : $"{roomName} (missing)";
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            if (EditorGUI.DropdownButton(menuRect, new GUIContent(label, "Use another room, a new one, or a separate copy of this one."),
                    FocusType.Passive, EditorStyles.popup))
            {
                bool editable = GUI.enabled;
                var menu = new GenericMenu();
                foreach (var room in config.rooms.Where(x => x != null))
                {
                    string name = room.name;
                    var content = new GUIContent($"{name}  ({Size(room)})");
                    if (editable)
                        menu.AddItem(content, name == roomName, () => Edit(c => SetRoom(c, l, p, e, name)));
                    else
                        menu.AddDisabledItem(content, name == roomName);
                }
                if (config.rooms.Count > 0)
                    menu.AddSeparator("");
                Item(menu, "New room", editable, () => Edit(c => SetRoom(c, l, p, e, NewRoom(c, null))));
                if (r >= 0 && others.Count > 0)
                    Item(menu, "Separate copy for this environment", editable,
                        () => Edit(c => SetRoom(c, l, p, e, NewRoom(c, c.FindRoom(roomName)))));
                menu.DropDown(menuRect);
            }

            if (r < 0)
            {
                EditorGUI.indentLevel = indent;
                return;
            }

            var prop = rooms.GetArrayElementAtIndex(r);
            var nameProp = prop.FindPropertyRelative("name");
            string oldName = nameProp.stringValue;
            EditorGUI.DelayedTextField(new Rect(row.x, row.y, row.width - menuWidth - 2, row.height), nameProp, GUIContent.none);
            EditorGUI.indentLevel = indent;
            if (nameProp.stringValue != oldName)
            {
                // Keep the environments that use it pointing at it
                string newName = nameProp.stringValue;
                Edit(c =>
                {
                    foreach (var environment in c.listeners.Where(x => x != null).SelectMany(x => x.paths).Where(x => x != null)
                                 .SelectMany(x => x.environments).Where(x => x != null))
                        if (environment.room == oldName)
                            environment.room = newName;
                });
            }

            var size = prop.FindPropertyRelative("size");
            var values = new[] { size.vector3Value.x, size.vector3Value.y, size.vector3Value.z };
            EditorGUI.BeginChangeCheck();
            MultiFloatRow(new GUIContent("Size (m)", "Length (front to back), width (left to right) and height, in metres."),
                new[] { new GUIContent("L", "Length, front to back"), new GUIContent("W", "Width, left to right"), new GUIContent("H", "Height") }, values);
            if (EditorGUI.EndChangeCheck())
                size.vector3Value = new Vector3(Mathf.Max(0.1f, values[0]), Mathf.Max(0.1f, values[1]), Mathf.Max(0.1f, values[2]));

            EditorGUILayout.Space(4);
            DrawWalls(prop, config.rooms[r]);
        }

        private static void SetRoom(BRTConfiguration c, int l, int p, int e, string roomName)
        {
            var environment = c.listeners[l].paths[p].environments[e];
            string previous = environment.room;
            environment.room = roomName;
            RemoveUnusedRooms(c, new[] { previous });
        }

        // The environments using a room, as "listener/path/environment".
        private List<string> UsersOf(string roomName)
        {
            var users = new List<string>();
            foreach (var listener in Config.listeners.Where(x => x != null))
                foreach (var path in listener.paths.Where(x => x != null))
                    foreach (var environment in path.environments.Where(x => x != null))
                        if (environment.UsesRoom && environment.room == roomName)
                            users.Add($"{listener.name}/{path.name}/{environment.name}");
            return users;
        }

        // --------------------------------------------------------------------
        // Files
        // --------------------------------------------------------------------

        // A file on one line: the data (its versions at different sample rates are one choice), the
        // rate it'll be used at and an icon if there's anything to know, with a line below for
        // problems. With inherited set, the empty choice is "the listener's" and stands for that
        // file. Below a file of its own, which version to load.
        private static void DrawFile(string label, SerializedProperty selectionProp, BRTResourceType type, ResourceSelection inherited)
        {
            Styles.Init();
            var assetProp = selectionProp.FindPropertyRelative("asset");
            var matchProp = selectionProp.FindPropertyRelative("matchOutputRate");
            var versionsProp = selectionProp.FindPropertyRelative("versions");
            var groups = SofaLibrary.Groups(type);

            var selection = ToSelection(selectionProp);
            var own = selection.asset;
            bool hasOwn = !selection.IsEmpty;
            var effective = hasOwn ? selection : inherited;
            var status = Plan(type, effective);
            int level = LevelOf(status);

            string noneLabel = inherited == null ? "None"
                : inherited.IsEmpty ? "Listener's (none)" : $"Listener's ({GroupName(inherited.Name)})";

            var options = new List<string> { noneLabel };
            options.AddRange(groups.Select(GroupLabel));
            int group = own != null ? groups.FindIndex(g => Array.IndexOf(g, own) >= 0) : -1;
            int index = group + 1;
            if (hasOwn && group < 0)
            {
                options.Add($"{selection.Name} (missing)");
                index = options.Count - 1;
            }

            const float rateWidth = 56, iconWidth = 18;
            var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent(label, AddingFiles(type)));
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            var popupRect = new Rect(rect.x, rect.y, rect.width - rateWidth - iconWidth - 4, rect.height);
            int chosen = EditorGUI.Popup(popupRect, index, options.ToArray());
            if (chosen != index)
            {
                if (chosen == 0)
                    SetFile(selectionProp, null);
                else if (chosen - 1 < groups.Count)
                    SetFile(selectionProp, PreferredVersion(groups[chosen - 1]));
            }

            if (status.use != ResourceUse.NotSelected && status.use != ResourceUse.Failed)
            {
                var used = status.usedFile != null ? status.usedFile : effective?.asset;
                var info = BRTSystem.GetResourceInfo(used);
                string rate = status.fileSampleRate > 0 ? $"{status.fileSampleRate / 1000f:0.#} kHz" : "";
                string tooltip = info.IsValid ? $"{AssetDatabase.GetAssetPath(used)}\n{Describe(info)}\n{status.message}" : status.message;
                if (GUI.Button(new Rect(popupRect.xMax + 4, rect.y, rateWidth, rect.height), new GUIContent(rate, tooltip + "\nClick to show it in the Project window."), Styles.Detail))
                    EditorGUIUtility.PingObject(used);
            }

            if (level > Ok)
                GUI.Label(new Rect(rect.xMax - iconWidth, rect.y + 1, iconWidth, rect.height - 2), new GUIContent(Styles.Icon(level), status.message));

            EditorGUI.indentLevel = indent;

            if (level >= Warning)
                EditorGUILayout.LabelField(" ", status.message, Styles.Problem(level));

            if (own != null && group >= 0)
                DrawVersion(type, own, selectionProp, matchProp, groups[group]);
        }

        // How to get a file into a picker.
        private static string AddingFiles(BRTResourceType type) => type switch
        {
            BRTResourceType.HRTF => "SOFA files imported as HRTFs. To add your own, put a .sofa file anywhere under Assets: " +
                                    "files of impulse responses are imported as HRTFs.",
            BRTResourceType.NFC => "SOFA files imported as near-field filters. To add your own, put a .sofa file anywhere " +
                                   "under Assets: files of second-order sections are imported as near-field filters.",
            BRTResourceType.BRIR => "SOFA files imported as BRIRs. To add your own, put a .sofa file anywhere under Assets, " +
                                    "select it and set Used as to BRIR in the Inspector.",
            _ => "SOFA files imported as directivities. To add your own, put a .sofa file anywhere under Assets, " +
                 "select it and set Used as to Directivity in the Inspector.",
        };

        // Chooses a file, with its versions at other rates while the output rate is matched. Null clears it.
        private static void SetFile(SerializedProperty selectionProp, SofaFile file)
        {
            selectionProp.FindPropertyRelative("asset").objectReferenceValue = file;
            selectionProp.FindPropertyRelative("oldName").stringValue = "";
            SetVersions(selectionProp, file, selectionProp.FindPropertyRelative("matchOutputRate").boolValue);
        }

        private static void SetVersions(SerializedProperty selectionProp, SofaFile file, bool matchOutputRate)
        {
            var versionsProp = selectionProp.FindPropertyRelative("versions");
            var versions = file != null && matchOutputRate ? SofaLibrary.Versions(file).Where(v => v != file).ToArray() : new SofaFile[0];
            versionsProp.arraySize = versions.Length;
            for (int i = 0; i < versions.Length; i++)
                versionsProp.GetArrayElementAtIndex(i).objectReferenceValue = versions[i];
        }

        // "Folder/Name  (44.1 · 48 · 96 kHz)": a group of files with the rates in their names, in a
        // submenu for its folder.
        private static string GroupLabel(SofaFile[] files)
        {
            string location = SofaLibrary.Location(files[0]);
            string name = (location.Length > 0 ? location + "/" : "") + GroupName(files[0].name);
            var rates = files.Select(f => BRTResourceCatalog.SplitSampleRate(f.name).sampleRate).Where(r => r > 0).Distinct().ToList();
            return rates.Count == 0 ? name : $"{name}  ({string.Join(" · ", rates.Select(r => $"{r / 1000f:0.#}"))} kHz)";
        }

        private static string GroupName(string file) => string.IsNullOrEmpty(file) ? "" : BRTResourceCatalog.GroupName(file);

        // The version made for the output rate, or else the highest rate, as resampling down loses less.
        private static SofaFile PreferredVersion(SofaFile[] versions) =>
            versions.FirstOrDefault(f => BRTResourceCatalog.SplitSampleRate(f.name).sampleRate == AudioSettings.outputSampleRate)
            ?? versions[versions.Length - 1];

        // Which version of a file to load: the one for the output rate, or always one of them.
        private static void DrawVersion(BRTResourceType type, SofaFile file, SerializedProperty selectionProp,
            SerializedProperty matchProp, SofaFile[] versions)
        {
            if (versions.Length < 2)
                return;

            const string tooltip = "Which version of this data to load. \"Matching the output rate\" loads the one made for the " +
                                   "rate the project runs at, or resamples another if there's none. A fixed version is " +
                                   "always loaded, and resampled when the output rate differs. Builds include only the " +
                                   "versions that can be loaded.";
            var options = new List<string> { "Matching the output rate" };
            options.AddRange(versions.Select(v =>
            {
                int rate = BRTResourceCatalog.SplitSampleRate(v.name).sampleRate;
                return rate > 0 ? $"Always the {rate / 1000f:0.#} kHz file" : $"Always {v.name}";
            }));
            int index = matchProp.boolValue ? 0 : Array.IndexOf(versions, file) + 1;

            EditorGUI.indentLevel++;
            int chosen = EditorGUILayout.Popup(new GUIContent("Version", tooltip), index, options.Select(o => new GUIContent(o)).ToArray());
            if (chosen != index)
            {
                matchProp.boolValue = chosen == 0;
                SetFile(selectionProp, chosen > 0 ? versions[chosen - 1] : file);
            }

            // The versions are taken to be the same data; show it when they don't look like it.
            if (matchProp.boolValue)
            {
                var selected = BRTSystem.GetResourceInfo(file);
                var ratesSeen = new HashSet<int>();
                if (selected.IsValid)
                    ratesSeen.Add(selected.sampleRate);
                foreach (var version in versions.Where(v => v != file))
                    foreach (var problem in VersionProblems(type, version, selected, ratesSeen))
                        EditorGUILayout.LabelField(" ", $"{version.name}: {problem}", Styles.Problem(Warning));
            }
            EditorGUI.indentLevel--;
        }

        // Differences between another version and the selected file, so they're visible before the
        // version is relied on.
        private static List<string> VersionProblems(BRTResourceType type, SofaFile version, SofaInfo selected, HashSet<int> ratesSeen)
        {
            var problems = new List<string>();
            var info = BRTSystem.GetResourceInfo(version);
            if (!info.IsValid)
            {
                problems.Add(Plan(type, new ResourceSelection(version) { matchOutputRate = false }).message);
                return problems;
            }

            if (selected.IsValid)
            {
                if (info.isFIR != 0 && selected.isFIR != 0)
                {
                    float difference = info.levelDb - selected.levelDb;
                    if (Mathf.Abs(difference) >= 1f)
                        problems.Add($"{Mathf.Abs(difference):0.0} dB {(difference > 0 ? "louder" : "quieter")} than the selected file.");
                }

                if (info.measurements != selected.measurements || info.receivers != selected.receivers || info.emitters != selected.emitters)
                    problems.Add($"{info.measurements} measurements and {info.receivers} receivers; the selected file has " +
                                 $"{selected.measurements} and {selected.receivers}. It's probably not the same data.");
            }

            if (!ratesSeen.Add(info.sampleRate))
                problems.Add($"{Hz(info.sampleRate)}, like a file before it, so it's never used.");

            return problems;
        }

        // A BRIR's fades, in milliseconds.
        private static void DrawWindow(SerializedProperty brir)
        {
            if (brir.FindPropertyRelative("asset").objectReferenceValue == null)
                return;

            var window = brir.FindPropertyRelative("window");
            EditorGUI.indentLevel++;
            FadeField("Fade in (ms)", "Removes the start of each impulse response, e.g. its direct sound when an HRTF path renders that. 0 for none.",
                window.FindPropertyRelative("fadeInMs"), window.FindPropertyRelative("fadeInRampMs"));
            FadeField("Fade out (ms)", "Shortens each impulse response. 0 for none.",
                window.FindPropertyRelative("fadeOutMs"), window.FindPropertyRelative("fadeOutRampMs"));
            EditorGUI.indentLevel--;
        }

        private static void FadeField(string label, string tooltip, SerializedProperty centre, SerializedProperty ramp)
        {
            var values = new[] { centre.floatValue, ramp.floatValue };
            EditorGUI.BeginChangeCheck();
            MultiFloatRow(new GUIContent(label, tooltip),
                new[] { new GUIContent("At", "Centre of the fade"), new GUIContent("Ramp", "Length of the fade") }, values);
            if (EditorGUI.EndChangeCheck())
            {
                centre.floatValue = Mathf.Max(0, values[0]);
                ramp.floatValue = Mathf.Max(0, values[1]);
            }
        }

        // --------------------------------------------------------------------
        // Rooms
        // --------------------------------------------------------------------

        // Each wall's material, the reverberation time they give, and the absorption per band in a
        // foldout. Editing a band makes that wall's material custom.
        private static void DrawWalls(SerializedProperty roomProp, Room room)
        {
            var walls = roomProp.FindPropertyRelative("walls");
            if (walls.arraySize != Room.WallCount)
                walls.arraySize = Room.WallCount;

            var materials = WallMaterial.All;
            var options = materials.Select(m => new GUIContent(m.Name, m.Description)).ToList();
            int custom = options.Count;
            options.Add(new GUIContent("Custom", "Absorption set per band, below."));

            var current = Enumerable.Range(0, Room.WallCount).Select(w => MaterialIndex(walls.GetArrayElementAtIndex(w), custom)).ToArray();

            // All walls at once
            bool same = current.All(i => i == current[0]);
            var allOptions = new List<GUIContent>(options.Take(custom)) { new GUIContent(same ? "Custom" : "Mixed") };
            int allIndex = same && current[0] != custom ? current[0] : custom;
            int all = EditorGUILayout.Popup(new GUIContent("All surfaces", "Give every wall, the floor and the ceiling one material."), allIndex, allOptions.ToArray());
            if (all != allIndex && all < custom)
                for (int w = 0; w < Room.WallCount; w++)
                    SetMaterial(walls.GetArrayElementAtIndex(w), materials[all]);

            EditorGUI.indentLevel++;
            for (int w = 0; w < Room.WallCount; w++)
            {
                var wall = walls.GetArrayElementAtIndex(w);
                int chosen = EditorGUILayout.Popup(new GUIContent(Room.WallNames[w]), current[w], options.ToArray());
                if (chosen == current[w])
                    continue;
                if (chosen < custom)
                    SetMaterial(wall, materials[chosen]);
                else
                    wall.FindPropertyRelative("material").stringValue = "";
            }
            EditorGUI.indentLevel--;

            // How it sounds: the mid-frequency reverberation time, with every band in the tooltip
            float mid = (room.EstimatedReverbTime(3) + room.EstimatedReverbTime(4)) / 2;
            string bands = string.Join("\n", Enumerable.Range(0, Room.BandCount).Select(b =>
                $"{BandLabel(b)} Hz: {Seconds(room.EstimatedReverbTime(b))}"));
            EditorGUILayout.LabelField(
                new GUIContent("Reverberation", "Estimated time for sound to decay by 60 dB (Eyring), from the size and absorption. " +
                                                "A guide to how the room will sound, not a measurement of the simulation."),
                new GUIContent($"about {Seconds(mid)} at 500 Hz–1 kHz", bands));

            walls.isExpanded = EditorGUILayout.Foldout(walls.isExpanded,
                new GUIContent("Absorption per band", "Each surface's absorption coefficient per octave band: 0 reflects all, 1 absorbs all."), true);
            if (walls.isExpanded)
                DrawAbsorption(walls);
        }

        // The material a wall's absorption is, or custom: its label if the absorption still matches,
        // otherwise any material it matches.
        private static int MaterialIndex(SerializedProperty wall, int custom)
        {
            var bandsProp = wall.FindPropertyRelative("absorption");
            var bands = Enumerable.Range(0, bandsProp.arraySize).Select(i => bandsProp.GetArrayElementAtIndex(i).floatValue).ToArray();
            var materials = WallMaterial.All;

            int labelled = Array.FindIndex(materials, m => m.Name == wall.FindPropertyRelative("material").stringValue);
            if (labelled >= 0 && materials[labelled].Matches(bands))
                return labelled;
            int matching = Array.FindIndex(materials, m => m.Matches(bands));
            return matching >= 0 ? matching : custom;
        }

        private static void SetMaterial(SerializedProperty wall, WallMaterial material)
        {
            wall.FindPropertyRelative("material").stringValue = material.Name;
            var bands = wall.FindPropertyRelative("absorption");
            var values = material.Absorption;
            bands.arraySize = values.Length;
            for (int i = 0; i < values.Length; i++)
                bands.GetArrayElementAtIndex(i).floatValue = values[i];
        }

        private static string BandLabel(int band)
        {
            float f = Room.BandFrequencies[band];
            return f >= 1000 ? $"{f / 1000:0.#}k" : $"{f:0.#}";
        }

        private static string Seconds(float t) => float.IsInfinity(t) ? "endless" : t < 10 ? $"{t:0.00} s" : $"{t:0} s";

        // A row per surface, indented like the material popups, with the bands lined up with the
        // fields above.
        private static void DrawAbsorption(SerializedProperty walls)
        {
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel++;

            var (headerLabel, header) = AbsorptionRow();
            EditorGUI.indentLevel = 0;
            EditorGUI.LabelField(headerLabel, new GUIContent("Hz", "Octave band centre frequencies"), EditorStyles.miniLabel);
            float cell = header.width / Room.BandCount;
            for (int band = 0; band < Room.BandCount; band++)
                EditorGUI.LabelField(new Rect(header.x + band * cell, header.y, cell, header.height), BandLabel(band), EditorStyles.centeredGreyMiniLabel);
            EditorGUI.indentLevel = indent + 1;

            for (int wall = 0; wall < Room.WallCount; wall++)
            {
                var wallProp = walls.GetArrayElementAtIndex(wall);
                var bands = wallProp.FindPropertyRelative("absorption");
                if (bands.arraySize != Room.BandCount)
                    bands.arraySize = Room.BandCount;

                var (label, cells) = AbsorptionRow();
                EditorGUI.indentLevel = 0;
                EditorGUI.LabelField(label, Room.WallNames[wall]);
                for (int band = 0; band < Room.BandCount; band++)
                {
                    var value = bands.GetArrayElementAtIndex(band);
                    float edited = Mathf.Clamp01(EditorGUI.FloatField(
                        new Rect(cells.x + band * cell + 1, cells.y, cell - 2, cells.height), value.floatValue));
                    if (edited != value.floatValue)
                    {
                        value.floatValue = edited;
                        wallProp.FindPropertyRelative("material").stringValue = "";
                    }
                }
                EditorGUI.indentLevel = indent + 1;
            }

            EditorGUI.indentLevel = indent;
        }

        // A row of the absorption table: its label, and the cells starting at the field column, or
        // after a short label when the field column would make them too narrow to read.
        private static (Rect label, Rect cells) AbsorptionRow()
        {
            const float minCell = 30, shortLabel = 60;
            var full = EditorGUILayout.GetControlRect();
            var indented = EditorGUI.IndentedRect(full);
            float x = full.x + EditorGUIUtility.labelWidth;
            if ((full.xMax - x) / Room.BandCount < minCell)
                x = indented.x + shortLabel;
            return (new Rect(indented.x, full.y, x - indented.x, full.height), new Rect(x, full.y, full.xMax - x, full.height));
        }

        // --------------------------------------------------------------------
        // Helpers
        // --------------------------------------------------------------------

        private static void DetailHeader(string title, string brtName)
        {
            Styles.Init();
            var rect = EditorGUILayout.GetControlRect(false, 20);
            GUI.Label(rect, title, EditorStyles.boldLabel);
            GUI.Label(rect, brtName, Styles.RightDetail);
            EditorGUILayout.Space(2);
        }

        // A section's title in the label column, bold, with an optional note beside it.
        private static void SectionLabel(string title, string note)
        {
            var style = EditorStyles.wordWrappedMiniLabel;
            float noteWidth = EditorGUIUtility.currentViewWidth - EditorGUIUtility.labelWidth - 30;
            float height = note == null ? EditorGUIUtility.singleLineHeight
                : Mathf.Max(EditorGUIUtility.singleLineHeight, style.CalcHeight(new GUIContent(note), noteWidth));
            var rect = EditorGUILayout.GetControlRect(false, height);
            var noteRect = EditorGUI.PrefixLabel(new Rect(rect.x, rect.y, rect.width, EditorGUIUtility.singleLineHeight),
                new GUIContent(title, note), EditorStyles.boldLabel);
            if (note != null)
            {
                int indent = EditorGUI.indentLevel;
                EditorGUI.indentLevel = 0;
                EditorGUI.LabelField(new Rect(noteRect.x, rect.y, noteRect.width, height), note, style);
                EditorGUI.indentLevel = indent;
            }
        }

        // Several numbers on one row. EditorGUI.MultiFloatField with a label moves the fields to a
        // second line, over the next row, when the view isn't in wide mode (the Spatializer window isn't).
        private static void MultiFloatRow(GUIContent label, GUIContent[] parts, float[] values)
        {
            var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), label);
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            EditorGUI.MultiFloatField(rect, parts, values);
            EditorGUI.indentLevel = indent;
        }

        // Toggles two to a row: (field, label, tooltip).
        private static void Toggles(SerializedProperty parent, List<(string field, string label, string tooltip)> items)
        {
            for (int i = 0; i < items.Count; i += 2)
            {
                var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent(i == 0 ? "Options" : " "));
                int indent = EditorGUI.indentLevel;
                EditorGUI.indentLevel = 0;
                float half = rect.width / 2;
                for (int k = 0; k < 2 && i + k < items.Count; k++)
                {
                    var (field, label, tooltip) = items[i + k];
                    var prop = parent.FindPropertyRelative(field);
                    prop.boolValue = EditorGUI.ToggleLeft(new Rect(rect.x + k * half, rect.y, half, rect.height),
                        new GUIContent(label, tooltip), prop.boolValue);
                }
                EditorGUI.indentLevel = indent;
            }
        }

        private static void Separator()
        {
            var rect = EditorGUILayout.GetControlRect(false, 1);
            EditorGUI.DrawRect(rect, new Color(0.5f, 0.5f, 0.5f, 0.35f));
        }

        private static string Describe(RenderPath path)
        {
            var parts = new List<string> { ModelLabel(path.model), $"gain {path.gain:0.##}" };
            if (path.UsesHRTF && path.nearField)
                parts.Add("near field");
            if (path.UsesBRIR && path.fileOverrides?.BRIR != null && !path.fileOverrides.BRIR.IsEmpty)
                parts.Add("own BRIR");
            if (path.UsesHRTF && path.fileOverrides?.HRTF != null && !path.fileOverrides.HRTF.IsEmpty)
                parts.Add("own HRTF");
            if (!path.enabled)
                parts.Add("off");
            return string.Join(" · ", parts);
        }

        // "SDN · direct sound + reflections · Room 6 × 5 × 3 m"
        private string Describe(PathEnvironment environment)
        {
            var parts = new List<string>
            {
                environment.type switch { EnvironmentType.SDN => "SDN", EnvironmentType.ISM => "ISM", _ => EnvironmentLabel(environment.type) }
            };

            bool direct = environment.directPath;
            bool reflections = environment.reverbPath && environment.UsesRoom;
            parts.Add(direct && reflections ? "direct sound + reflections"
                : direct ? "direct sound"
                : reflections ? "reflections only"
                : "renders nothing");

            if (environment.UsesRoom)
            {
                var room = Config.FindRoom(environment.room);
                parts.Add(room != null ? $"{room.name} {Size(room)}" : string.IsNullOrEmpty(environment.room) ? "no room" : $"{environment.room} missing");
            }
            if (!environment.enabled)
                parts.Add("off");
            return string.Join(" · ", parts);
        }

        private static string Size(Room room) => $"{room.size.x:0.##} × {room.size.y:0.##} × {room.size.z:0.##} m";

        private static string Describe(SofaInfo info)
        {
            double seconds = info.Duration;
            string length = seconds < 1 ? $"{seconds * 1000:0.#} ms" : $"{seconds:0.##} s";
            string measurements = info.measurements == 1 ? "1 measurement" : $"{info.measurements} measurements";
            return $"{info.sampleRate} Hz · {measurements} · {length}";
        }

        private static string ModelLabel(PathModel model) => model switch
        {
            PathModel.DirectHRTF => "HRTF",
            PathModel.AmbisonicHRTF => "Ambisonic HRTF",
            PathModel.DirectBRIR => "BRIR",
            PathModel.AmbisonicBRIR => "Ambisonic BRIR",
            _ => model.ToString()
        };

        private static string ModelTooltip(PathModel model) => model switch
        {
            PathModel.DirectHRTF => "Convolves each source with the HRTF. Can have environments.",
            PathModel.AmbisonicHRTF => "Renders sources through ambisonic virtual loudspeakers with the HRTF: cheaper with many sources. Can have environments.",
            PathModel.DirectBRIR => "Convolves each source with the BRIR: the measured room.",
            PathModel.AmbisonicBRIR => "Renders sources through ambisonic virtual loudspeakers with the BRIR: cheaper with many sources.",
            _ => ""
        };

        private static string EnvironmentLabel(EnvironmentType type) => type switch
        {
            EnvironmentType.FreeField => "Free field",
            EnvironmentType.SDN => "SDN room",
            EnvironmentType.ISM => "ISM reflections",
            _ => type.ToString()
        };

        private static string EnvironmentTooltip(EnvironmentType type) => type switch
        {
            EnvironmentType.FreeField => "Propagation delay and distance attenuation of the direct sound, without a room.",
            EnvironmentType.SDN => "A shoebox room simulated with a scattering delay network: direct sound and reverberation.",
            EnvironmentType.ISM => "Early reflections of a shoebox room, simulated with image sources.",
            _ => ""
        };

        private static string DefaultName(EnvironmentType type) => EnvironmentLabel(type);

        private static string TypeLabel(BRTResourceType type) => type switch
        {
            BRTResourceType.NFC => "Near-field filter",
            _ => type.ToString()
        };

        private static bool IsEmpty(ResourceSelection selection) => selection == null || selection.IsEmpty;

        private static string UniqueName(string baseName, IEnumerable<string> existing)
        {
            var names = new HashSet<string>(existing.Where(n => n != null));
            string candidate = baseName;
            for (int i = 2; names.Contains(candidate); i++)
                candidate = $"{baseName} {i}";
            return candidate;
        }

        private static ResourceSelection ToSelection(SerializedProperty selectionProp)
        {
            var versionsProp = selectionProp.FindPropertyRelative("versions");
            var selection = new ResourceSelection(selectionProp.FindPropertyRelative("asset").objectReferenceValue as SofaFile)
            {
                matchOutputRate = selectionProp.FindPropertyRelative("matchOutputRate").boolValue,
                oldName = selectionProp.FindPropertyRelative("oldName").stringValue,
            };
            for (int i = 0; i < versionsProp.arraySize; i++)
                selection.versions.Add(versionsProp.GetArrayElementAtIndex(i).objectReferenceValue as SofaFile);
            return selection;
        }

        private static string Hz(int sampleRate) => $"{sampleRate / 1000f:0.#} kHz";

        private static class Styles
        {
            public static GUIStyle Name, BoldName, Detail, RightDetail;
            private static GUIStyle warning, error;
            private static Texture infoIcon, warningIcon, errorIcon;

            public static Color SelectedColor => EditorGUIUtility.isProSkin
                ? new Color32(44, 93, 135, 255)
                : new Color32(143, 181, 233, 255);

            public static void Init()
            {
                if (Name != null)
                    return;

                var grey = EditorGUIUtility.isProSkin ? new Color(0.62f, 0.62f, 0.62f) : new Color(0.38f, 0.38f, 0.38f);
                Name = new GUIStyle(EditorStyles.label) { clipping = TextClipping.Clip };
                BoldName = new GUIStyle(EditorStyles.boldLabel) { clipping = TextClipping.Clip };
                Detail = new GUIStyle(EditorStyles.label) { clipping = TextClipping.Clip };
                Detail.normal.textColor = grey;
                RightDetail = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
                RightDetail.normal.textColor = grey;

                warning = new GUIStyle(EditorStyles.wordWrappedMiniLabel);
                warning.normal.textColor = EditorGUIUtility.isProSkin ? new Color(0.95f, 0.75f, 0.3f) : new Color(0.6f, 0.4f, 0f);
                error = new GUIStyle(EditorStyles.wordWrappedMiniLabel);
                error.normal.textColor = EditorGUIUtility.isProSkin ? new Color(1f, 0.45f, 0.4f) : new Color(0.75f, 0.1f, 0.1f);

                infoIcon = EditorGUIUtility.IconContent("console.infoicon.sml").image;
                warningIcon = EditorGUIUtility.IconContent("console.warnicon.sml").image;
                errorIcon = EditorGUIUtility.IconContent("console.erroricon.sml").image;
            }

            public static Texture Icon(int level)
            {
                Init();
                return level >= Error ? errorIcon : level == Warning ? warningIcon : infoIcon;
            }

            public static GUIStyle Problem(int level)
            {
                Init();
                return level >= Error ? error : warning;
            }
        }
    }
}
