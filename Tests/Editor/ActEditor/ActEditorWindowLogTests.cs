using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Ticket 05 窗口级回归：右栏只余节点属性（无内嵌预览视图、渲染纹理与自动建立的旧预览场景）；
    /// 事件日志移到时间轴所在的中间列底部，默认折叠但持续采集，用真实 UI Toolkit 指针/滚轮交互驱动展开、滚动与清空。
    /// Window-level regression for the collapsible event log under the timeline and for removing the right-hand preview panel.
    /// </summary>
    [TestFixture]
    public class ActEditorWindowLogTests
    {
        private const string AssetKey = "UFlow.ActEditor.CurrentAssetPath";
        private const string SelectionKey = "UFlow.ActEditor.Selection";
        private const string SidebarTabKey = "UFlow.ActEditor.ActiveSidebarTab";
        // 旧克隆预览已退役（ticket 12）：仅保留对旧命名的只读负向检查，确认窗口/预览不再产生旧预览场景、RT 或克隆对象。
        private const string LegacyPreviewSceneName = "Act Preview";
        private const string LegacyRenderTextureName = "ActPreviewView";
        private const string LegacySceneRootName = "ActPreviewSceneRoot";
        private const string LegacyCameraName = "ActPreviewCamera";
        private const string LegacyLightName = "ActPreviewLight";
        private const string LegacyCloneSuffix = " (Act Preview Clone)";
        private const int PointerId = 0;
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private string _savedAssetPath;
        private string _savedSelection;
        private string _savedSidebarTab;
        private bool _windowWasOpen;
        private string _folder;
        private string _assetPath;
        private string _manyAssetPath;
        private EditorWindow _window;
        private ActEditorSession _session;
        private ActPreviewController _preview;
        private GameObject _source;
        private ActPreviewSceneScope _scope;
        private bool _cleanedUp;
        private int _baselinePreviewCount;
        private int _baselinePreviewRtCount;
        private string _baselineActiveScenePath;

        [SetUp]
        public void SetUp()
        {
            _savedAssetPath = SessionState.GetString(AssetKey, string.Empty);
            _savedSelection = SessionState.GetString(SelectionKey, string.Empty);
            _savedSidebarTab = SessionState.GetString(SidebarTabKey, string.Empty);
            SessionState.EraseString(SidebarTabKey);

            // 每次从干净的「无窗口」状态打开真实窗口，才能验证「打开窗口不自动建立旧预览场景/RT」。
            var existing = Resources.FindObjectsOfTypeAll<ActEditorWindow>();
            _windowWasOpen = existing.Length > 0;
            if (_windowWasOpen)
            {
                for (var i = 0; i < existing.Length; i++)
                {
                    if (existing[i] != null)
                    {
                        existing[i].Close();
                    }
                }
            }

            _cleanedUp = false;
            _baselinePreviewCount = EditorSceneManager.previewSceneCount;
            _baselinePreviewRtCount = CountPreviewRenderTextures();
            _baselineActiveScenePath = SceneManager.GetActiveScene().path;

            _folder = "Assets/__ActLogTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_folder));

            // 简单语义资产：hit 在 0.25s 进入、0.75s 退出（Both）；done 在 1.0s 进入；时长 1.25s。
            _assetPath = _folder + "/LogSemantics.asset";
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            AddTrack(asset, "Events",
                EventNode(0.25f, 0.5f, "hit", ActEventTrigger.Both, "hit-node"),
                EventNode(1.0f, 0.25f, "done", ActEventTrigger.Enter, "done-node"));
            AddTrack(asset, "Move", TransformNode());
            AssetDatabase.CreateAsset(asset, _assetPath);

            // 多事件资产：24 个 Both 事件键（48 条边界），用于展开日志后滚动历史。
            _manyAssetPath = _folder + "/LogScroll.asset";
            var many = ActAsset.CreateNew();
            many.tracks.Clear();
            var manyTrack = new ActTrack { name = "Events" };
            for (var i = 0; i < 24; i++)
            {
                manyTrack.nodes.Add(EventNode(0.1f + i * 0.1f, 0.04f, "k" + i, ActEventTrigger.Both, "k" + i + "-node"));
            }

            many.tracks.Add(manyTrack);
            AssetDatabase.CreateAsset(many, _manyAssetPath);
            AssetDatabase.SaveAssets();

            // Ticket 07：预览直接驱动当前活动专用 ACT 场景里的真实对象（不再克隆工作场景对象）。
            _scope = ActPreviewSceneScope.Begin("__ActLogStage_");
            _scope.CreateWorkScene();
            var dedicated = _scope.CreateDedicatedScene();
            _source = new GameObject("ActLogTestSource");
            _source.transform.position = Vector3.zero;
            _source.transform.rotation = Quaternion.identity;
            _scope.SaveDedicatedScene(dedicated);
            _baselineActiveScenePath = _scope.DedicatedScenePath;
        }

        [TearDown]
        public void TearDown()
        {
            Cleanup();
        }

        private void Cleanup()
        {
            if (_cleanedUp)
            {
                return;
            }

            _cleanedUp = true;

            try
            {
                if (_window != null)
                {
                    _window.Close();
                    _window = null;
                    _session = null;
                    _preview = null;
                }
            }
            catch (Exception)
            {
                // 关窗尽力而为，不应掩盖断言失败。
            }

            try
            {
                _scope?.End();
                _scope = null;
            }
            catch (Exception)
            {
                // 还原临时场景/设置。
            }

            SessionState.SetString(AssetKey, _savedAssetPath ?? string.Empty);
            SessionState.SetString(SelectionKey, _savedSelection ?? string.Empty);
            if (string.IsNullOrEmpty(_savedSidebarTab))
            {
                SessionState.EraseString(SidebarTabKey);
            }
            else
            {
                SessionState.SetString(SidebarTabKey, _savedSidebarTab);
            }

            if (!string.IsNullOrEmpty(_folder) && AssetDatabase.IsValidFolder(_folder))
            {
                AssetDatabase.DeleteAsset(_folder);
            }

            AssetDatabase.Refresh();
        }

        // ------------------------------------------------------------------ fixture helpers

        private static ActTrack AddTrack(ActAsset asset, string name, params ActNode[] nodes)
        {
            var track = new ActTrack { name = name };
            for (var i = 0; i < nodes.Length; i++)
            {
                if (nodes[i] != null)
                {
                    track.nodes.Add(nodes[i]);
                }
            }

            asset.tracks.Add(track);
            return track;
        }

        private static ActEventKeyNode EventNode(float start, float length, string key, ActEventTrigger trigger, string id)
        {
            return new ActEventKeyNode
            {
                id = id,
                start = start,
                length = length,
                key = key,
                trigger = trigger
            };
        }

        private static ActTransformNode TransformNode()
        {
            return new ActTransformNode
            {
                id = "log-move",
                start = 0f,
                length = 0.5f,
                channel = ActTransformChannel.EulerRotation,
                space = ActTransformSpace.Local,
                fromValue = Vector3.zero,
                toValue = new Vector3(0f, 0f, 90f),
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = ActTransformEndBehavior.Keep
            };
        }

        private static object ReadField(object target, string name)
        {
            Assert.That(target, Is.Not.Null, "ReadField(" + name + "): target is null");
            var field = target.GetType().GetField(name, Flags);
            Assert.That(field, Is.Not.Null, "field " + name + " not found on " + target.GetType().Name);
            return field.GetValue(target);
        }

        private static bool ReadBool(object target, string name)
        {
            return (bool)ReadField(target, name);
        }

        private static VisualElement FindByName(VisualElement root, string name)
        {
            if (root == null)
            {
                return null;
            }

            if (root.name == name)
            {
                return root;
            }

            var children = root.Children();
            for (var i = 0; i < children.Count(); i++)
            {
                var nested = FindByName(children.ElementAt(i), name);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        private static bool IsDescendantOf(VisualElement element, VisualElement ancestor)
        {
            if (element == null || ancestor == null)
            {
                return false;
            }

            for (var current = element; current != null; current = current.parent)
            {
                if (ReferenceEquals(current, ancestor))
                {
                    return true;
                }
            }

            return false;
        }

        private static int ChildIndex(VisualElement parent, VisualElement child)
        {
            var children = parent.Children().ToList();
            return children.IndexOf(child);
        }

        private static List<VisualElement> LogRows(VisualElement content)
        {
            return content.Children().Where(c => c.name != null && c.name.StartsWith("ActPreviewLogRow_", StringComparison.Ordinal)).ToList();
        }

        private static int CountPreviewRenderTextures()
        {
            var textures = Resources.FindObjectsOfTypeAll<RenderTexture>();
            var count = 0;
            for (var i = 0; i < textures.Length; i++)
            {
                if (textures[i] != null && textures[i].name == LegacyRenderTextureName)
                {
                    count++;
                }
            }

            return count;
        }

        private static int CountActPreviewScenes()
        {
            var all = Resources.FindObjectsOfTypeAll<GameObject>();
            var handles = new HashSet<int>();
            for (var i = 0; i < all.Length; i++)
            {
                var go = all[i];
                if (go == null)
                {
                    continue;
                }

                var scene = go.scene;
                if (!scene.IsValid() || !EditorSceneManager.IsPreviewScene(scene) || IsUnityInternalPreviewScene(scene))
                {
                    continue;
                }

                if (scene.name == LegacyPreviewSceneName || IsActPreviewObjectName(go.name))
                {
                    handles.Add(scene.handle);
                }
            }

            return handles.Count;
        }

        private static int CountActPreviewObjects()
        {
            var all = Resources.FindObjectsOfTypeAll<GameObject>();
            var count = 0;
            for (var i = 0; i < all.Length; i++)
            {
                var go = all[i];
                if (go == null)
                {
                    continue;
                }

                var scene = go.scene;
                if (scene.IsValid() && EditorSceneManager.IsPreviewScene(scene) && !IsUnityInternalPreviewScene(scene) && IsActPreviewObjectName(go.name))
                {
                    count++;
                }
            }

            return count;
        }

        private static bool IsUnityInternalPreviewScene(Scene scene)
        {
            // Unity SceneView 自带的灯光预览场景（CustomLightsScene-…）不属于 Act 预览。
            return scene.name != null && scene.name.StartsWith("CustomLightsScene", StringComparison.Ordinal);
        }

        private static bool IsActPreviewObjectName(string name)
        {
            return name == LegacyCameraName || name == LegacySceneRootName || name == LegacyLightName ||
                   (name != null && name.EndsWith(LegacyCloneSuffix, StringComparison.Ordinal));
        }

        private static IEnumerator WaitFrames(int count)
        {
            for (var i = 0; i < count; i++)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }
        }

        private static EventBase NewPointerEvent(Type eventType, int button, float x, float y)
        {
            var evt = (EventBase)Activator.CreateInstance(eventType);
            var pbase = eventType;
            while (pbase != null && !(pbase.IsGenericType && pbase.GetGenericTypeDefinition().Name == "PointerEventBase`1"))
            {
                pbase = pbase.BaseType;
            }

            Assert.That(pbase, Is.Not.Null, "no PointerEventBase ancestor for " + eventType.Name);
            pbase.GetProperty("pointerId").SetValue(evt, PointerId, null);
            pbase.GetProperty("button").SetValue(evt, button, null);
            pbase.GetProperty("position").SetValue(evt, new Vector3(x, y, 0f), null);
            return evt;
        }

        private static void SendDown(VisualElement target, float x, float y)
        {
            target.SendEvent(NewPointerEvent(typeof(PointerDownEvent), 0, x, y));
        }

        private static void SendMove(VisualElement target, float x, float y)
        {
            target.SendEvent(NewPointerEvent(typeof(PointerMoveEvent), 0, x, y));
        }

        private static void SendUp(VisualElement target, float x, float y)
        {
            target.SendEvent(NewPointerEvent(typeof(PointerUpEvent), 0, x, y));
        }

        /// <summary>向真实控件发 PointerDown → PointerUp（经 Button 的 Clickable 触发 ClickEvent）。</summary>
        private static void Click(VisualElement target)
        {
            Assert.That(target, Is.Not.Null, "Click: target is null");
            var center = target.worldBound.center;
            SendDown(target, center.x, center.y);
            SendUp(target, center.x, center.y);
        }

        private static void SendWheel(VisualElement target, float deltaY)
        {
            var evt = new WheelEvent();
            typeof(WheelEvent).GetProperty("delta", Flags).SetValue(evt, new Vector3(0f, deltaY, 0f));
            typeof(WheelEvent).GetProperty("mousePosition", Flags).SetValue(evt,
                new Vector2(target.worldBound.center.x, target.worldBound.center.y));
            target.SendEvent(evt);
        }

        private static float RulerTimeX(VisualElement ruler, float pixelsPerSecond, float time)
        {
            return ruler.worldBound.x + time * pixelsPerSecond;
        }

        /// <summary>在真实刻度尺上发 PointerDown → PointerMove → PointerUp，把预览擦洗到目标时刻。</summary>
        private static void Scrub(VisualElement root, VisualElement ruler, float pixelsPerSecond, float fromTime, float toTime)
        {
            var y = ruler.worldBound.y + ruler.worldBound.height * 0.5f;
            SendDown(ruler, RulerTimeX(ruler, pixelsPerSecond, fromTime), y);
            SendMove(root, RulerTimeX(ruler, pixelsPerSecond, toTime), y);
            SendUp(root, RulerTimeX(ruler, pixelsPerSecond, toTime), y);
        }

        // ------------------------------------------------------------------ window helpers

        /// <summary>打开新的真实 ActEditorWindow 并等待 UI 布局完成。</summary>
        private IEnumerator OpenWindow(float width, float height)
        {
            _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
            _window.Show();
            _window.ShowTab();
            EditorApplication.QueuePlayerLoopUpdate();

            var position = _window.position;
            _window.position = new Rect(position.x, position.y, width, height);

            VisualElement root = null;
            VisualElement ruler = null;
            for (var i = 0; i < 300; i++)
            {
                _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
                root = _window.rootVisualElement;
                ruler = ReadField(_window, "_rulerCanvas") as VisualElement;
                if (root != null && root.panel != null && ruler != null && ruler.panel != null &&
                    ruler.worldBound.width > 100f && FindByName(root, "ActSidebarTabs") != null)
                {
                    break;
                }

                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            Assert.That(root, Is.Not.Null, "窗口 rootVisualElement 为空");
            Assert.That(root.panel, Is.Not.Null, "窗口 UI 未挂到面板（ShowTab 失败？）");
            Assert.That(ruler, Is.Not.Null, "刻度尺画布未建立");
            Assert.That(ruler.worldBound.width, Is.GreaterThan(100f), "刻度尺宽度为 0（布局未完成）");
            _session = (ActEditorSession)ReadField(_window, "_session");
            _preview = (ActPreviewController)ReadField(_window, "_preview");
            Assert.That(_session, Is.Not.Null);
            Assert.That(_preview, Is.Not.Null);
            yield return WaitFrames(10);
        }

        /// <summary>打开窗口、打开指定资产并在专用场景里选定真实预览目标（不克隆、不写目标）。</summary>
        private IEnumerator PreparePreview(string assetPath, float width, float height)
        {
            yield return OpenWindow(width, height);
            var root = _window.rootVisualElement;
            PointerCaptureHelper.ReleasePointer(root.panel, PointerId);
            var cancel = _window.GetType().GetMethod("CancelTimelineGesture", Flags);
            if (cancel != null)
            {
                cancel.Invoke(_window, null);
            }

            Assert.That(_session.Open(assetPath), Is.True, "session.Open 测试 Act 失败：" + assetPath);
            Assert.That(_preview.SetTarget(_source), Is.True, "预览目标选择失败：" + _preview.LastActionMessage);

            for (var i = 0; i < 180; i++)
            {
                var ruler = ReadField(_window, "_rulerCanvas") as VisualElement;
                if (ruler != null && ruler.panel != null && ruler.worldBound.width >= 100f &&
                    _preview.State == ActPreviewState.Idle && _preview.Target != null &&
                    ReferenceEquals(_preview.Asset, _session.CurrentAsset))
                {
                    break;
                }

                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            Assert.That(_preview.Asset, Is.SameAs(_session.CurrentAsset), "预览控制器应绑定当前 Act");
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Idle), "选定源后应为 Idle：" + _preview.GateReason);
            Assert.That(_preview.Target, Is.SameAs(_source), "预览目标应为专用场景里的真实对象");
            yield return WaitFrames(6);
        }

        // ------------------------------------------------------------------ tests: right column / no auto preview

        [UnityTest]
        public IEnumerator RightColumn_ContainsOnlyInspector_AndUsesFullColumnHeight()
        {
            yield return OpenWindow(1080f, 620f);

            var root = _window.rootVisualElement;
            var rightColumn = FindByName(root, "ActRightColumn");
            var inspector = FindByName(root, "ActInspectorPanel");
            var inspectorBody = FindByName(root, "ActInspectorBody");
            Assert.That(rightColumn, Is.Not.Null, "找不到 ActRightColumn");
            Assert.That(inspector, Is.Not.Null, "找不到 ActInspectorPanel");
            Assert.That(inspectorBody, Is.Not.Null, "找不到 ActInspectorBody");

            // 右侧不再有「ACT 预览」面板、内嵌图像、隔离场景标签，也没有旧事件日志。
            Assert.That(FindByName(root, "ActPreviewPanel"), Is.Null, "右侧不应再有 ACT 预览面板");
            Assert.That(FindByName(root, "ActPreviewView"), Is.Null, "窗口内不应再有内嵌预览图 ActPreviewView");
            Assert.That(FindByName(root, "ActPreviewSceneLabel"), Is.Null, "旧预览场景标签应随预览面板移除");

            var logList = FindByName(root, "ActPreviewLogList");
            var logHeader = FindByName(root, "ActPreviewLogHeader");
            var clearButton = FindByName(root, "ActPreviewClearLogButton");
            Assert.That(logList, Is.Not.Null, "事件日志应仍在窗口内（已移到中间列）");
            Assert.That(logHeader, Is.Not.Null, "事件日志标题行应仍在窗口内");
            Assert.That(clearButton, Is.Not.Null, "事件日志清空按钮应仍在窗口内");
            Assert.That(IsDescendantOf(logList, rightColumn), Is.False, "事件日志不应再位于右栏");
            Assert.That(IsDescendantOf(logHeader, rightColumn), Is.False, "事件日志标题不应再位于右栏");

            var rightChildren = rightColumn.Children().ToList();
            Assert.That(rightChildren.Count, Is.EqualTo(1), "右栏应只容纳节点属性面板一个子元素");
            Assert.That(rightChildren[0].name, Is.EqualTo("ActInspectorPanel"));
            Assert.That(rightChildren[0], Is.SameAs(inspector));

            // 节点属性利用原先被预览面板占用的高度（旧布局右栏 507px 时属性面板只有 202px）。
            Assert.That(inspector.worldBound.yMin, Is.EqualTo(rightColumn.worldBound.yMin).Within(1f), "节点属性应从右栏顶部开始");
            Assert.That(inspector.worldBound.yMax, Is.LessThanOrEqualTo(rightColumn.worldBound.yMax + 0.5f), "节点属性不得超出右栏");
            Assert.That(rightColumn.worldBound.yMax - inspector.worldBound.yMax, Is.LessThanOrEqualTo(10f), "节点属性应只留底部外边距");
            Assert.That(inspector.layout.height, Is.GreaterThanOrEqualTo(430f), "最小窗口下节点属性应占满右栏释放出的高度");
            Assert.That(inspectorBody.layout.height, Is.GreaterThanOrEqualTo(390f), "节点属性滚动区应使用释放出的高度");
            Assert.That(inspector.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 0.5f), "节点属性不得被窗口底部裁掉");
        }

        [UnityTest]
        public IEnumerator OpeningWindow_DoesNotCreatePreviewSceneOrRenderTexture_CloseLeavesNoResidue()
        {
            var previewScenesBefore = EditorSceneManager.previewSceneCount;
            var renderTexturesBefore = CountPreviewRenderTextures();
            var activeSceneBefore = SceneManager.GetActiveScene().path;
            var activeDirtyBefore = SceneManager.GetActiveScene().isDirty;
            Assert.That(previewScenesBefore, Is.EqualTo(_baselinePreviewCount));
            Assert.That(renderTexturesBefore, Is.EqualTo(_baselinePreviewRtCount));

            yield return OpenWindow(1080f, 620f);
            yield return WaitFrames(20);

            // 打开真实窗口后：不新建旧临时 Act 预览场景，不创建/占用 RT，不切场景。
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previewScenesBefore),
                "打开窗口不应自动新建旧的临时 Act 预览场景（previewSceneCount 不应增加）");
            Assert.That(CountActPreviewScenes(), Is.EqualTo(0), "打开窗口不应存在 Act Preview 预览场景");
            Assert.That(CountActPreviewObjects(), Is.EqualTo(0), "打开窗口不应存在预览相机/根/灯光/克隆临时对象");
            Assert.That(CountPreviewRenderTextures(), Is.EqualTo(renderTexturesBefore), "打开窗口不应创建 ActPreviewView 渲染纹理");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(activeSceneBefore), "打开窗口不应切换或改动活动场景");
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.EqualTo(activeDirtyBefore), "打开窗口不应改变工作场景的脏状态");
            Assert.That(_preview.IsDedicatedSceneActive, Is.True, "活动场景是专用 ACT 场景");
            Assert.That(_preview.Target, Is.Null, "只打开窗口不自动选目标");
            Assert.That(_preview.Runner, Is.Null, "只打开窗口不挂载任何 Runner");
            Assert.That(_preview.IsRoundOpen, Is.False, "只打开窗口不开始预览轮");
            Assert.That(_source.GetComponent<ActRunner>() == null, Is.True, "只打开窗口不在目标上留下临时 Runner");
            Assert.That(CountActPreviewObjects(), Is.EqualTo(0), "不存在旧克隆/预览相机/预览灯光临时对象");
            Assert.That(_source.name, Is.EqualTo("ActLogTestSource"), "目标未被改名/克隆");
            Assert.That(FindByName(_window.rootVisualElement, "ActPreviewView"), Is.Null);

            _window.Close();
            _window = null;
            yield return WaitFrames(8);

            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previewScenesBefore), "关闭窗口后不应有预览场景残留");
            Assert.That(CountActPreviewScenes(), Is.EqualTo(0), "关闭窗口后不应有 Act Preview 场景残留");
            Assert.That(CountActPreviewObjects(), Is.EqualTo(0), "关闭窗口后不应有临时预览对象残留");
            Assert.That(CountPreviewRenderTextures(), Is.EqualTo(renderTexturesBefore), "关闭窗口后不应有渲染纹理残留");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(activeSceneBefore), "关闭窗口不应切换活动场景");
            Assert.That(_source.GetComponent<ActRunner>() == null, Is.True, "关闭窗口后不留下临时 Runner");
        }

        [UnityTest]
        public IEnumerator CloseWindow_AfterDirectPreviewRunning_RestoresRealTargetRemovesTempRunner_NoCloneSceneOrRenderTexture()
        {
            var previewScenesBefore = EditorSceneManager.previewSceneCount;
            var renderTexturesBefore = CountPreviewRenderTextures();

            yield return PreparePreview(_assetPath, 1283f, 800f);

            // 直接预览：目标就是场景里的真实对象，不建旧临时预览场景、不产生克隆/工具相机/RT。
            Assert.That(_preview.Target, Is.SameAs(_source), "预览目标是场景里的真实对象");
            Assert.That(_source.GetComponent<ActRunner>() == null, Is.True, "仅选目标不挂临时 Runner（首个有效动作才挂）");
            Assert.That(_preview.IsRoundOpen, Is.False, "仅选目标不开轮");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previewScenesBefore), "不再建立旧临时预览场景");
            Assert.That(CountPreviewRenderTextures(), Is.EqualTo(renderTexturesBefore), "选择预览目标不应创建 ActPreviewView 渲染纹理");
            Assert.That(CountActPreviewObjects(), Is.EqualTo(0), "不存在旧克隆/预览相机/预览灯光临时对象");

            // 真实擦洗驱动真实目标的 Transform；不创建或驱动任何 RT。
            var root = _window.rootVisualElement;
            var ruler = (VisualElement)ReadField(_window, "_rulerCanvas");
            var pixelsPerSecond = (float)ReadField(_window, "_pixelsPerSecond");
            Scrub(root, ruler, pixelsPerSecond, 0f, 0.9f);
            yield return WaitFrames(8);
            Assert.That(_preview.Time, Is.EqualTo(0.9f).Within(0.02f), "测试前提：擦洗已驱动预览控制器");
            Assert.That(_preview.IsRoundOpen, Is.True, "正在擦洗的轮仍未结束");
            Assert.That(_preview.RoundSerial, Is.EqualTo(1));
            Assert.That(_source.transform.localEulerAngles.z, Is.GreaterThan(45f), "真实目标已被求值（旋转）");
            Assert.That(_source.name, Is.EqualTo("ActLogTestSource"), "真实目标未被改名/克隆");
            Assert.That(_source.GetComponent<ActRunner>(), Is.Not.Null, "首次有效动作后挂临时 Runner");
            Assert.That(CountPreviewRenderTextures(), Is.EqualTo(renderTexturesBefore), "擦洗后仍不应出现 ActPreviewView 渲染纹理");

            _window.Close();
            _window = null;
            yield return WaitFrames(8);

            Assert.That(_preview.IsDisposed, Is.True, "关窗应释放预览控制器");
            Assert.That(_preview.Target, Is.Null, "关窗结束本轮并清空目标");
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f), "关窗时间归 0");
            Assert.That(_source.transform.localEulerAngles.z, Is.EqualTo(0f).Within(0.6f), "关窗先还原真实目标到轮初基线");
            Assert.That(_source.GetComponent<ActRunner>() == null, Is.True, "关窗移除临时 Runner，不给场景留下运行时组件");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previewScenesBefore), "不建立/不残留旧临时预览场景");
            Assert.That(CountActPreviewScenes(), Is.EqualTo(0), "关窗后不应残留 Act Preview 场景");
            Assert.That(CountActPreviewObjects(), Is.EqualTo(0), "关窗后不应残留临时预览对象（相机/根/灯光/克隆）");
            Assert.That(CountPreviewRenderTextures(), Is.EqualTo(renderTexturesBefore), "关窗后不应残留预览渲染纹理");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_baselineActiveScenePath), "关窗后活动场景应保持原样");
        }

        // ------------------------------------------------------------------ tests: log workspace

        [UnityTest]
        public IEnumerator LogPanel_SitsBelowTimelineInMiddleColumn_DefaultCollapsed_WithAlwaysVisibleHeaderAndCount()
        {
            yield return OpenWindow(1283f, 800f);
            yield return WaitFrames(6);

            var root = _window.rootVisualElement;
            var middle = FindByName(root, "ActMiddleColumn");
            var timeline = FindByName(root, "ActTimelinePanel");
            var rightColumn = FindByName(root, "ActRightColumn");
            var logPanel = FindByName(root, "ActPreviewLogPanel");
            var header = FindByName(root, "ActPreviewLogHeader");
            var countLabel = FindByName(root, "ActPreviewLogCountLabel") as Label;
            var list = FindByName(root, "ActPreviewLogList") as ScrollView;
            var toggle = FindByName(root, "ActPreviewLogToggleButton") as Button;
            var clear = FindByName(root, "ActPreviewClearLogButton") as Button;

            Assert.That(middle, Is.Not.Null, "找不到中间列 ActMiddleColumn");
            Assert.That(timeline, Is.Not.Null, "找不到时间轴 ActTimelinePanel");
            Assert.That(logPanel, Is.Not.Null, "找不到日志面板 ActPreviewLogPanel");
            Assert.That(header, Is.Not.Null, "找不到日志标题行 ActPreviewLogHeader");
            Assert.That(countLabel, Is.Not.Null, "找不到日志条数标签 ActPreviewLogCountLabel");
            Assert.That(list, Is.Not.Null, "找不到日志滚动区 ActPreviewLogList");
            Assert.That(toggle, Is.Not.Null, "找不到日志折叠/展开按钮 ActPreviewLogToggleButton");
            Assert.That(clear, Is.Not.Null, "找不到日志清空按钮 ActPreviewClearLogButton");

            // 中间列 = 时间轴 + 下方日志；日志不再属于右栏。
            Assert.That(IsDescendantOf(timeline, middle), Is.True, "时间轴应位于中间列");
            Assert.That(IsDescendantOf(logPanel, middle), Is.True, "日志应位于时间轴所在的中间列");
            Assert.That(timeline.parent, Is.SameAs(middle), "时间轴应作为中间列的直接子项");
            Assert.That(logPanel.parent, Is.SameAs(middle), "日志面板应作为中间列的直接子项");
            Assert.That(ChildIndex(middle, timeline), Is.LessThan(ChildIndex(middle, logPanel)), "日志应在时间轴下方");
            Assert.That(IsDescendantOf(logPanel, rightColumn), Is.False, "日志不应再位于右栏");
            Assert.That(IsDescendantOf(logPanel, FindByName(root, "ActLeftColumn")), Is.False, "日志不应位于左栏");

            // 默认折叠：只隐藏内容，标题行与条数始终可见。
            Assert.That(ReadBool(_window, "_previewLogExpanded"), Is.False, "事件日志默认应折叠");
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "默认折叠只隐藏日志内容");
            Assert.That(header.resolvedStyle.display, Is.Not.EqualTo(DisplayStyle.None), "折叠时标题行应仍可见");
            Assert.That(countLabel.resolvedStyle.display, Is.Not.EqualTo(DisplayStyle.None), "折叠时当前条数应仍可见");
            Assert.That(toggle.resolvedStyle.display, Is.Not.EqualTo(DisplayStyle.None), "折叠/展开控件应始终可见");
            Assert.That(clear.resolvedStyle.display, Is.Not.EqualTo(DisplayStyle.None), "清空按钮应始终可见");
            Assert.That(countLabel.text, Is.EqualTo("0 条"), "初始条数应为 0 条");
            Assert.That(toggle.text, Does.Contain("预览事件日志"), "标题按钮应始终标明「预览事件日志」");
            Assert.That(clear.text, Is.EqualTo("清空"));

            // 几何：标题行始终可见；折叠时日志只占标题行高度，时间轴占中间列其余高度。
            Assert.That(header.layout.height, Is.GreaterThanOrEqualTo(12f), "标题行应保持可用高度");
            Assert.That(header.worldBound.yMax, Is.LessThanOrEqualTo(logPanel.worldBound.yMax + 0.5f), "标题行应在日志面板内");
            Assert.That(logPanel.worldBound.yMin, Is.GreaterThanOrEqualTo(timeline.worldBound.yMax - 0.5f), "日志应在时间轴下方且不重叠");
            Assert.That(logPanel.worldBound.yMax, Is.LessThanOrEqualTo(middle.worldBound.yMax + 0.5f), "日志应在中间列内");
            Assert.That(middle.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 0.5f), "中间列不得超出窗口底部");
            Assert.That(timeline.layout.height, Is.GreaterThan(middle.layout.height * 0.75f), "折叠时时间轴应占中间列其余高度");
            Assert.That(timeline.layout.height + logPanel.layout.height, Is.GreaterThan(middle.layout.height - 24f),
                "中间列高度应只由时间轴与折叠后的日志（含外边距）分配");
            Assert.That(logPanel.layout.height, Is.LessThan(60f), "折叠时日志区只占标题行高度");
        }

        [UnityTest]
        public IEnumerator CollapsedLog_CollectsEvents_ExpandShowsLatest_CollapseKeepsCounting_ReverseScrubKeepsSemantics()
        {
            yield return PreparePreview(_assetPath, 1283f, 800f);

            var root = _window.rootVisualElement;
            var ruler = (VisualElement)ReadField(_window, "_rulerCanvas");
            var pixelsPerSecond = (float)ReadField(_window, "_pixelsPerSecond");
            var list = (ScrollView)FindByName(root, "ActPreviewLogList");
            var content = list.contentContainer;
            var countLabel = FindByName(root, "ActPreviewLogCountLabel") as Label;
            var toggle = FindByName(root, "ActPreviewLogToggleButton") as Button;

            Assert.That(ReadBool(_window, "_previewLogExpanded"), Is.False, "测试前提：日志默认折叠");
            Assert.That(content.childCount, Is.EqualTo(0), "折叠时不重建隐藏日志行");

            // 折叠状态下真实擦洗越过 hit 的 Enter@0.25：条数增长、内容仍隐藏、列表不重建。
            Scrub(root, ruler, pixelsPerSecond, 0f, 0.5f);
            yield return WaitFrames(4);
            Assert.That(_preview.Events.Count, Is.EqualTo(1), "折叠不应停止事件采集（controller 事件列表应有 1 条）");
            Assert.That(countLabel.text, Is.EqualTo("1 条"), "折叠时标题条数应随采集增长");
            Assert.That(ReadBool(_window, "_previewLogExpanded"), Is.False, "采集事件不应自动展开日志");
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "折叠时内容仍应隐藏");
            Assert.That(content.childCount, Is.EqualTo(0), "折叠期间不应重建隐藏日志列表");

            // 继续向前擦洗越过 hit Exit@0.75 与 done Enter@1.0：累计 3 条，仍未展开。
            Scrub(root, ruler, pixelsPerSecond, 0.5f, 1.25f);
            yield return WaitFrames(4);
            Assert.That(_preview.Events.Count, Is.EqualTo(3), "测试前提：前向擦洗应记录 3 条事件");
            Assert.That(countLabel.text, Is.EqualTo("3 条"));
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(content.childCount, Is.EqualTo(0), "折叠期间不应重建隐藏日志列表");

            // 真实指针点击标题按钮展开：行来自同一 controller 事件列表，时间/Enter/Exit/擦洗格式保持。
            Click(toggle);
            yield return WaitFrames(4);
            Assert.That(ReadBool(_window, "_previewLogExpanded"), Is.True, "点击标题按钮应展开日志");
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "展开后日志内容应显示");
            Assert.That(countLabel.text, Is.EqualTo("3 条"));
            Assert.That(toggle.text, Does.Contain("▾"), "展开后标题应给出收起指示");
            var rows = LogRows(content);
            Assert.That(rows.Count, Is.EqualTo(3), "展开后应显示全部 3 条事件行");
            for (var i = 0; i < rows.Count; i++)
            {
                Assert.That(((Label)rows[i]).text, Is.EqualTo(_preview.Events[i].FormatLine()),
                    "第 " + i + " 行文案应与同一控制器事件列表的 FormatLine 一致");
            }

            Assert.That(((Label)rows[0]).text, Is.EqualTo("[0.25 s] ▶ 越过 hit · Enter · 擦洗"));
            Assert.That(((Label)rows[1]).text, Is.EqualTo("[0.75 s] ▶ 越过 hit · Exit · 擦洗"));
            Assert.That(((Label)rows[2]).text, Is.EqualTo("[1.00 s] ▶ 越过 done · Enter · 擦洗"));
            // 无新事件时跨帧等待不应逐帧重建日志列表（行实例保持不变）。
            var firstRowWhileExpanded = rows[0];
            yield return WaitFrames(6);
            Assert.That(LogRows(content)[0], Is.SameAs(firstRowWhileExpanded), "无新事件时不应逐帧重建日志列表");

            // 反向擦洗：反向标记与 Exit/Enter 语义仍由同一日志模型产生。
            Scrub(root, ruler, pixelsPerSecond, 1.25f, 0.5f);
            yield return WaitFrames(4);
            Assert.That(_preview.Events.Count, Is.EqualTo(5), "测试前提：反向擦洗应再记录 2 条越界事件");
            Assert.That(countLabel.text, Is.EqualTo("5 条"));
            rows = LogRows(content);
            Assert.That(rows.Count, Is.EqualTo(5));
            Assert.That(((Label)rows[3]).text, Is.EqualTo("[1.00 s] ↶ 反向越过 done · Enter · 擦洗"));
            Assert.That(((Label)rows[4]).text, Is.EqualTo("[0.75 s] ↶ 反向越过 hit · Exit · 擦洗"));
            Assert.That(_preview.Events[3].FromScrub, Is.True);
            Assert.That(_preview.Events[3].Reverse, Is.True);

            // 再次真实点击标题按钮收起：内容隐藏，之后的事件继续采集，条数仍增长。
            Click(toggle);
            yield return WaitFrames(4);
            Assert.That(ReadBool(_window, "_previewLogExpanded"), Is.False, "再次点击标题按钮应收起日志");
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "收起后日志内容应隐藏");
            Assert.That(toggle.text, Does.Contain("▸"), "收起后标题应给出展开指示");
            var rowsBefore = content.childCount;
            var hiddenRowInstance = LogRows(content)[0];

            Scrub(root, ruler, pixelsPerSecond, 0.5f, 1.25f);
            yield return WaitFrames(4);
            Assert.That(_preview.Events.Count, Is.EqualTo(7), "收起后擦洗应继续记录 2 条事件");
            Assert.That(countLabel.text, Is.EqualTo("7 条"), "收起时标题条数仍应增长");
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(content.childCount, Is.EqualTo(rowsBefore), "收起期间不应重建隐藏日志列表");
            Assert.That(LogRows(content)[0], Is.SameAs(hiddenRowInstance), "收起期间采集新事件不应重建隐藏的旧日志行");

            // 再次展开应看到最新记录（行数与最新一行文案随 controller 事件列表更新）。
            Click(toggle);
            yield return WaitFrames(4);
            Assert.That(ReadBool(_window, "_previewLogExpanded"), Is.True);
            rows = LogRows(content);
            Assert.That(rows.Count, Is.EqualTo(7), "再次展开应显示最新全部 7 条事件");
            Assert.That(((Label)rows[6]).text, Is.EqualTo(_preview.Events[6].FormatLine()));
            Assert.That(((Label)rows[6]).text, Is.EqualTo("[1.00 s] ▶ 越过 done · Enter · 擦洗"),
                "展开应看到收起期间采集的最新事件行");
        }

        [UnityTest]
        public IEnumerator CollapsedClear_UpdatesCount_AndNextExpandShowsEmptyStateNotStaleRows()
        {
            yield return PreparePreview(_assetPath, 1283f, 800f);

            var root = _window.rootVisualElement;
            var ruler = (VisualElement)ReadField(_window, "_rulerCanvas");
            var pixelsPerSecond = (float)ReadField(_window, "_pixelsPerSecond");
            var countLabel = FindByName(root, "ActPreviewLogCountLabel") as Label;
            var toggle = FindByName(root, "ActPreviewLogToggleButton") as Button;
            var clear = FindByName(root, "ActPreviewClearLogButton") as Button;
            var list = (ScrollView)FindByName(root, "ActPreviewLogList");
            var content = list.contentContainer;
            var jsonBefore = EditorJsonUtility.ToJson(_session.CurrentAsset);

            // 折叠时先采集事件并展开生成行，再收起；随后在折叠状态点「清空」。
            Scrub(root, ruler, pixelsPerSecond, 0f, 1.25f);
            yield return WaitFrames(4);
            Click(toggle);
            yield return WaitFrames(4);
            Assert.That(LogRows(content).Count, Is.EqualTo(3), "测试前提：展开后有 3 条事件行");
            Click(toggle);
            yield return WaitFrames(4);
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "测试前提：日志已收起");

            Assert.That(clear.worldBound.height, Is.GreaterThan(10f), "折叠时「清空」按钮仍应可见可点");
            Click(clear);
            yield return WaitFrames(4);
            Assert.That(_preview.Events.Count, Is.EqualTo(0), "折叠时清空应清除 controller 事件日志");
            Assert.That(countLabel.text, Is.EqualTo("0 条"), "折叠时清空后标题条数应为 0 条");
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "清空不应自动展开日志");
            Assert.That(EditorJsonUtility.ToJson(_session.CurrentAsset), Is.EqualTo(jsonBefore), "折叠时清空日志不得修改 Act 数据");

            // 清空后折叠期间再把播放头从 1.25 s 反向擦洗到 0.5 s：应记录 2 条反向越界事件（done@1.0、hit@0.75），
            // 展开只显示清空后的新事件 + 正确条数（不含清空前的旧行残留）。
            Scrub(root, ruler, pixelsPerSecond, 1.25f, 0.5f);
            yield return WaitFrames(4);
            Assert.That(_preview.Events.Count, Is.EqualTo(2), "清空后折叠期间仍应继续采集");
            Assert.That(countLabel.text, Is.EqualTo("2 条"), "清空后折叠期间条数应继续增长");
            Click(toggle);
            yield return WaitFrames(4);
            var rows = LogRows(content);
            Assert.That(rows.Count, Is.EqualTo(2), "展开后应只显示清空后的新事件，不得残留清空前的旧行");
            Assert.That(((Label)rows[0]).text, Is.EqualTo("[1.00 s] ↶ 反向越过 done · Enter · 擦洗"));
            Assert.That(((Label)rows[0]).text, Is.EqualTo(_preview.Events[0].FormatLine()));
            Assert.That(((Label)rows[1]).text, Is.EqualTo(_preview.Events[1].FormatLine()));
            Assert.That(countLabel.text, Is.EqualTo("2 条"));

            // 再次折叠、清空并直接展开：应回到空态提示且条数为 0。
            Click(toggle);
            yield return WaitFrames(4);
            Click(clear);
            yield return WaitFrames(4);
            Click(toggle);
            yield return WaitFrames(4);
            Assert.That(countLabel.text, Is.EqualTo("0 条"));
            Assert.That(LogRows(content).Count, Is.EqualTo(0), "清空后展开不应有事件行");
            var empty = FindByName(content, "ActPreviewLogEmpty");
            Assert.That(empty, Is.Not.Null, "清空后展开应显示空态提示");
            Assert.That(empty.resolvedStyle.display, Is.Not.EqualTo(DisplayStyle.None), "清空空态应可见");
        }

        [UnityTest]
        public IEnumerator ExpandedLog_ShowsPlaybackRoundMarker_FromSameControllerEventList()
        {
            yield return PreparePreview(_assetPath, 1283f, 800f);

            var root = _window.rootVisualElement;
            var playButton = FindByName(root, "ActPreviewPlayButton");
            Assert.That(playButton, Is.Not.Null, "找不到预览播放按钮");
            _preview.SetLoop(true);

            // 真实点击播放按钮启动预览，再同步推进控制器（不让编辑器时钟插入）到第 2 轮并暂停。
            Click(playButton);
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Playing), "点击播放按钮应开始播放");
            _preview.Tick(0.15f);
            _preview.Tick(0.10f); // 0.25 → round 1 hit Enter
            var duration = _preview.Duration;
            Assert.That(duration, Is.GreaterThan(0.5f), "测试前提：Act 有时长");
            _preview.Tick(duration - _preview.Time + 0.15f); // 越过末尾并回绕到第 2 轮
            _preview.Tick(0.20f); // round 2 越过 0.25 → hit Enter
            _preview.Pause();

            var events = _preview.Events;
            Assert.That(events.Count, Is.GreaterThanOrEqualTo(2), "测试前提：播放应产生事件");
            Assert.That(events[events.Count - 1].Round, Is.EqualTo(2), "测试前提：最后一条事件应属于第 2 轮");
            Assert.That(events[events.Count - 1].FormatLine(), Does.Contain("第 2 轮"));

            yield return WaitFrames(4);
            var countLabel = FindByName(root, "ActPreviewLogCountLabel") as Label;
            Assert.That(countLabel.text, Is.EqualTo(events.Count + " 条"), "播放采集中标题条数应同步");

            Click(FindByName(root, "ActPreviewLogToggleButton"));
            yield return WaitFrames(4);
            var content = ((ScrollView)FindByName(root, "ActPreviewLogList")).contentContainer;
            var rows = LogRows(content);
            Assert.That(rows.Count, Is.EqualTo(events.Count), "展开应显示全部播放事件");
            for (var i = 0; i < rows.Count; i++)
            {
                Assert.That(((Label)rows[i]).text, Is.EqualTo(events[i].FormatLine()),
                    "播放事件第 " + i + " 行应与 controller 事件一致");
            }

            var lastText = ((Label)rows[rows.Count - 1]).text;
            Assert.That(lastText, Is.EqualTo("[0.25 s] ▶ hit · Enter · 播放 · 第 2 轮"),
                "轮次标记仍由同一日志模型产生并显示在时间轴下方日志中");
        }

        [UnityTest]
        public IEnumerator ExpandedLog_AtMinimumWindow_ScrollsAndClearsWithRealControls_WithoutBreakingLayout()
        {
            yield return PreparePreview(_manyAssetPath, 1080f, 620f);

            var root = _window.rootVisualElement;
            var ruler = (VisualElement)ReadField(_window, "_rulerCanvas");
            var pixelsPerSecond = (float)ReadField(_window, "_pixelsPerSecond");
            var timeline = FindByName(root, "ActTimelinePanel");
            var middle = FindByName(root, "ActMiddleColumn");
            var rightColumn = FindByName(root, "ActRightColumn");
            var inspector = FindByName(root, "ActInspectorPanel");
            var logPanel = FindByName(root, "ActPreviewLogPanel");
            var header = FindByName(root, "ActPreviewLogHeader");
            var countLabel = FindByName(root, "ActPreviewLogCountLabel") as Label;
            var list = (ScrollView)FindByName(root, "ActPreviewLogList");
            var content = list.contentContainer;
            var toggle = FindByName(root, "ActPreviewLogToggleButton") as Button;
            var clear = FindByName(root, "ActPreviewClearLogButton") as Button;

            var jsonBefore = EditorJsonUtility.ToJson(_session.CurrentAsset);
            var duration = _preview.Duration;
            Assert.That(duration, Is.GreaterThan(1.0f), "测试前提：多事件 Act 有足够时长");
            Scrub(root, ruler, pixelsPerSecond, 0f, duration - 0.02f);
            yield return WaitFrames(4);

            var events = _preview.Events;
            Assert.That(events.Count, Is.GreaterThanOrEqualTo(20), "测试前提：擦洗应记录足够多事件以滚动历史");
            Assert.That(countLabel.text, Is.EqualTo(events.Count + " 条"));
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "测试前提：日志初始折叠");

            var collapsedTimelineHeight = timeline.layout.height;
            var collapsedInspectorHeight = inspector.layout.height;
            var collapsedRightHeight = rightColumn.worldBound.height;

            // 真实点击展开日志。
            Click(toggle);
            yield return WaitFrames(8);
            Assert.That(ReadBool(_window, "_previewLogExpanded"), Is.True, "点击后日志应展开");
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "展开后应显示日志滚动区");
            Assert.That(header.resolvedStyle.display, Is.Not.EqualTo(DisplayStyle.None), "展开后标题行仍应可见");
            Assert.That(LogRows(content).Count, Is.EqualTo(events.Count), "展开后应构建全部事件行（当前条数）");
            Assert.That(list.contentContainer.layout.height, Is.GreaterThan(list.contentViewport.layout.height + 20f),
                "展开日志的内容应高于视口，历史可滚动");

            // 最小窗口下展开日志不得压坏右栏、时间轴或整个窗口布局。
            Assert.That(inspector.layout.height, Is.EqualTo(collapsedInspectorHeight).Within(2f), "展开日志不得挤压右栏节点属性");
            Assert.That(rightColumn.worldBound.height, Is.EqualTo(collapsedRightHeight).Within(2f), "展开日志不得改变右栏高度");
            Assert.That(inspector.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 0.5f), "右栏不得被窗口底部裁掉");
            Assert.That(timeline.layout.height, Is.LessThan(collapsedTimelineHeight - 50f), "展开日志应从中间列内为日志让出高度");
            Assert.That(timeline.layout.height, Is.GreaterThanOrEqualTo(240f), "展开日志后时间轴仍应保持可用高度");
            Assert.That(timeline.worldBound.yMax, Is.LessThanOrEqualTo(logPanel.worldBound.yMin + 0.5f), "日志与时间轴不得重叠");
            Assert.That(logPanel.worldBound.yMax, Is.LessThanOrEqualTo(middle.worldBound.yMax + 0.5f), "日志不得超出中间列");
            Assert.That(middle.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 0.5f), "中间列不得超出窗口底部");
            Assert.That(logPanel.layout.height, Is.LessThan(middle.layout.height * 0.5f), "展开日志最多占中间列一半高度，不得撑坏布局");
            Assert.That(list.layout.height, Is.GreaterThanOrEqualTo(40f), "展开后日志滚动区应保持可用高度");
            Assert.That(header.worldBound.yMax, Is.LessThanOrEqualTo(logPanel.worldBound.yMax + 0.5f), "标题行应在日志面板内");

            // 真实滚轮事件滚动日志历史。
            list.scrollOffset = Vector2.zero;
            yield return WaitFrames(2);
            SendWheel(LogRows(content)[0], 1f);
            yield return WaitFrames(4);
            Assert.That(list.scrollOffset.y, Is.GreaterThan(0.5f), "鼠标滚轮应能滚动展开的事件日志历史");

            // 滚到底可看到最新事件行，文案来自同一 controller 事件列表。
            list.scrollOffset = new Vector2(0f, 100000f);
            yield return WaitFrames(4);
            var rows = LogRows(content);
            var lastRow = rows[rows.Count - 1];
            Assert.That(((Label)lastRow).text, Is.EqualTo(events[events.Count - 1].FormatLine()));
            Assert.That(lastRow.worldBound.yMax, Is.LessThanOrEqualTo(list.contentViewport.worldBound.yMax + 1f),
                "滚动到底后最新事件行应位于日志视口内");
            Assert.That(lastRow.worldBound.yMin, Is.GreaterThanOrEqualTo(list.contentViewport.worldBound.yMin - 1f),
                "滚动到底后最新事件行应完整可读");

            // 真实点击「清空」：清空可见日志、条数为 0、显示空态，且不修改 Act 数据。
            Click(clear);
            yield return WaitFrames(4);
            Assert.That(_preview.Events.Count, Is.EqualTo(0), "清空应清除 controller 事件日志");
            Assert.That(countLabel.text, Is.EqualTo("0 条"), "清空后标题条数应为 0 条");
            Assert.That(LogRows(content).Count, Is.EqualTo(0), "清空后不应再有事件行");
            var empty = FindByName(content, "ActPreviewLogEmpty");
            Assert.That(empty, Is.Not.Null, "清空后应显示空态提示");
            Assert.That(empty.resolvedStyle.display, Is.Not.EqualTo(DisplayStyle.None), "清空空态应可见");
            Assert.That(content.childCount, Is.EqualTo(1), "清空后列表内容应只剩空态提示");
            Assert.That(EditorJsonUtility.ToJson(_session.CurrentAsset), Is.EqualTo(jsonBefore), "清空日志不得修改 Act 数据");

            // 再次真实点击收起：内容隐藏，时间轴高度还给时间轴，右栏保持不受影响。
            Click(toggle);
            yield return WaitFrames(8);
            Assert.That(ReadBool(_window, "_previewLogExpanded"), Is.False, "再次点击后日志应收起");
            Assert.That(list.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "收起后日志内容应隐藏");
            Assert.That(timeline.layout.height, Is.GreaterThan(collapsedTimelineHeight - 2f), "收起后时间轴应收回被日志占用的高度");
            Assert.That(inspector.layout.height, Is.EqualTo(collapsedInspectorHeight).Within(2f), "收起后右栏节点属性高度不变");
            Assert.That(countLabel.text, Is.EqualTo("0 条"), "收起后标题条数保持正确");
        }
    }
}
