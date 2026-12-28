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
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Ticket 06 窗口级回归：预览区顶部的「进入 ACT 预览场景」按钮 + 紧邻的小设置入口（就地输入/应用/红字）、
    /// Build 启用列表可见提示、改有效路径先停并还原旧预览并清空旧目标、仅打开窗口/改配置不建不切场景。
    /// 全程用真实 <see cref="ActEditorWindow"/> 与真实 UI Toolkit 指针点击；场景/设置改动都在 TearDown 还原。
    /// </summary>
    [TestFixture]
    public class ActEditorWindowDedicatedSceneTests
    {
        private const string AssetKey = "UFlow.ActEditor.CurrentAssetPath";
        private const string SelectionKey = "UFlow.ActEditor.Selection";
        private const string SidebarTabKey = "UFlow.ActEditor.ActiveSidebarTab";
        private const int PointerId = 0;
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private string _savedAssetPath;
        private string _savedSelection;
        private string _savedSidebarTab;
        private string _savedSettingsText;
        private EditorBuildSettingsScene[] _originalBuildScenes;
        private string _originalActiveScenePath;
        private bool _hadUntitledBaseline;

        private string _tempFolder;
        private string _workScenePath;
        private string _assetPath;
        private string _dedicatedPath;

        private EditorWindow _window;
        private ActEditorSession _session;
        private ActPreviewController _preview;
        private GameObject _source;
        private ActPreviewSceneScope _scope;
        private bool _cleanedUp;
        private int _seamCalls;
        private bool _seamResult;

        [SetUp]
        public void SetUp()
        {
            _savedAssetPath = SessionState.GetString(AssetKey, string.Empty);
            _savedSelection = SessionState.GetString(SelectionKey, string.Empty);
            _savedSidebarTab = SessionState.GetString(SidebarTabKey, string.Empty);
            SessionState.EraseString(SidebarTabKey);
            Selection.activeObject = null;
            _seamCalls = 0;
            _seamResult = false;

            CloseExistingWindows();

            _savedSettingsText = File.ReadAllText(ActEditorSettings.SettingsAssetPath);
            _originalBuildScenes = CopyBuildScenes(EditorBuildSettings.scenes);
            ActEditorSettings.ClearCache();
            ActEditorSettings.Load(true);

            var active = SceneManager.GetActiveScene();
            _originalActiveScenePath = active.path;
            _hadUntitledBaseline = string.IsNullOrEmpty(_originalActiveScenePath);

            _cleanedUp = false;
            _scope = ActPreviewSceneScope.Begin("__ActDedicatedWindowStage_");
            _scope.CreateWorkScene();
            _source = _scope.WorkTarget;
            _tempFolder = _scope.TempFolder;
            _workScenePath = _scope.WorkScenePath;
            _dedicatedPath = _tempFolder + "/Dedicated/Stage.unity";

            // 简单可擦洗 Act：0–0.5s 的 Z 轴欧拉旋转，用于验证预览轮次的时间/真实目标状态。
            _assetPath = _tempFolder + "/MoveAct.asset";
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var track = new ActTrack { name = "Move" };
            track.nodes.Add(new ActTransformNode
            {
                id = "move-node",
                start = 0f,
                length = 0.5f,
                channel = ActTransformChannel.EulerRotation,
                space = ActTransformSpace.Local,
                fromValue = Vector3.zero,
                toValue = new Vector3(0f, 0f, 90f),
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = ActTransformEndBehavior.Keep
            });
            asset.tracks.Add(track);
            AssetDatabase.CreateAsset(asset, _assetPath);
            AssetDatabase.SaveAssets();

            ActPreviewSceneService.SaveModifiedScenesConfirmation = null;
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
            ActPreviewSceneService.SaveModifiedScenesConfirmation = null;
            Selection.activeObject = null;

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
                // 关窗尽力而为，不掩盖断言失败。
            }

            try
            {
                EditorBuildSettings.scenes = CopyBuildScenes(_originalBuildScenes);
            }
            catch (Exception)
            {
                // 下面恢复原列表。
            }

            try
            {
                _scope?.End();
                _scope = null;
            }
            catch (Exception)
            {
                // 尽量还原临时场景/设置。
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

            Assert.That(File.ReadAllText(ActEditorSettings.SettingsAssetPath), Is.EqualTo(_savedSettingsText),
                "TearDown 必须把 ActEditorSettings.asset 原样恢复");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_originalActiveScenePath), "TearDown 必须还原开工前的活动场景");
            Assert.That(EditorBuildSettings.scenes.Length, Is.EqualTo(_originalBuildScenes.Length), "TearDown 必须还原 Build 场景列表");
            Assert.That(AssetDatabase.IsValidFolder(_tempFolder), Is.False, "TearDown 必须清理临时场景/资产目录");
            Assert.That(Resources.FindObjectsOfTypeAll<ActEditorWindow>().Length, Is.EqualTo(0), "TearDown 后不应残留 ActEditorWindow");
        }

        // ------------------------------------------------------------------ 1. 打开窗口：入口位置与不建不切

        [UnityTest]
        public IEnumerator OpenWindow_ShowsEnterAndSettingsEntryInPreviewArea_AndDoesNotCreateOrSwitchScene()
        {
            // 不修改设置：使用开工时（旧资产，场景路径字段缺省）的默认路径。
            var defaultPath = ActEditorSettings.DefaultActPreviewScenePath;
            var defaultFileExisted = File.Exists(ToProjectPath(defaultPath));
            var activePathBefore = SceneManager.GetActiveScene().path;
            var activeHandleBefore = SceneManager.GetActiveScene().handle;
            var previewSceneCountBefore = EditorSceneManager.previewSceneCount;

            yield return OpenWindow();

            var root = _window.rootVisualElement;
            var previewBar = FindByName(root, "ActPreviewBar");
            var enter = FindByName(root, "ActEnterPreviewSceneButton");
            var settingsButton = FindByName(root, "ActPreviewSceneSettingsButton");
            var entryRow = FindByName(root, "ActPreviewSceneEntryRow");
            var controlsRow = FindByName(root, "ActPreviewBarRow");
            var settingsRow = FindByName(root, "ActPreviewSceneSettingsRow");
            var error = FindByName(root, "ActPreviewScenePathError");
            var warning = FindByName(root, "ActPreviewSceneBuildWarning");
            var pathLabel = FindByName(root, "ActPreviewScenePathLabel") as Label;
            var stateLabel = FindByName(root, "ActDedicatedSceneStateLabel") as Label;
            var leftColumn = FindByName(root, "ActLeftColumn");
            var filePanel = FindByName(root, "ActFilePanel");
            var rootField = FindByName(root, "ActRootField");
            var tabs = FindByName(root, "ActSidebarTabs");

            Assert.That(enter, Is.Not.Null, "预览区应有「进入 ACT 预览场景」按钮 ActEnterPreviewSceneButton");
            Assert.That(settingsButton, Is.Not.Null, "预览区应有紧邻的小设置入口 ActPreviewSceneSettingsButton");
            Assert.That(previewBar, Is.Not.Null);
            Assert.That(IsDescendantOf(enter, previewBar), Is.True, "进入按钮必须在预览区 ActPreviewBar 内");
            Assert.That(IsDescendantOf(settingsButton, previewBar), Is.True, "设置入口必须在预览区 ActPreviewBar 内");
            Assert.That(IsDescendantOf(enter, leftColumn), Is.False, "进入按钮不得放在左栏页签里");
            Assert.That(IsDescendantOf(settingsButton, leftColumn), Is.False, "设置入口不得放在左栏页签/文件扫描根目录旁");
            Assert.That(IsDescendantOf(enter, filePanel), Is.False);
            Assert.That(IsDescendantOf(settingsButton, filePanel), Is.False);
            Assert.That(IsDescendantOf(rootField, leftColumn), Is.True, "夹具：扫描根目录输入框仍在左栏");
            Assert.That(IsDescendantOf(enter, tabs), Is.False, "入口不是左栏页签的一部分");

            Assert.That(((Button)enter).text, Is.EqualTo("进入 ACT 预览场景"));
            Assert.That(((Button)settingsButton).text, Does.Contain("设置"));
            Assert.That(enter.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(settingsButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(enter.worldBound.height, Is.GreaterThanOrEqualTo(16f), "进入按钮应可点（有可用高度）");
            Assert.That(settingsButton.worldBound.height, Is.GreaterThanOrEqualTo(16f));
            Assert.That(entryRow, Is.Not.Null);
            Assert.That(IsDescendantOf(enter, entryRow), Is.True);
            Assert.That(IsDescendantOf(settingsButton, entryRow), Is.True);

            // 紧邻：设置入口在进入按钮右侧、同一行，间距很小；且入口行位于预览控制行上方（预览区顶部）。
            Assert.That(settingsButton.worldBound.xMin, Is.GreaterThanOrEqualTo(enter.worldBound.xMax - 1f), "设置入口应紧邻进入按钮右侧");
            Assert.That(settingsButton.worldBound.xMin - enter.worldBound.xMax, Is.LessThanOrEqualTo(12f), "设置入口与进入按钮之间不应被其他控件隔开");
            Assert.That(Mathf.Abs(settingsButton.worldBound.center.y - enter.worldBound.center.y), Is.LessThanOrEqualTo(4f), "设置入口应与进入按钮同一行");
            Assert.That(settingsButton.worldBound.width, Is.LessThanOrEqualTo(90f), "设置入口应是小入口");
            Assert.That(entryRow.worldBound.yMax, Is.LessThanOrEqualTo(controlsRow.worldBound.yMin + 0.5f), "入口行应在预览控制行上方（预览区顶部）");

            // 就地输入/应用区默认收起且不占高度；错误与 Build 警告默认隐藏。
            Assert.That(settingsRow, Is.Not.Null, "应有就地输入/应用区 ActPreviewSceneSettingsRow");
            Assert.That(settingsRow.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "设置区默认收起");
            Assert.That(findChild(settingsRow, "ActPreviewScenePathField"), Is.Not.Null, "设置区应有路径输入框");
            Assert.That(findChild(settingsRow, "ActApplyPreviewScenePathButton"), Is.Not.Null, "设置区应有应用按钮");
            Assert.That(error, Is.Not.Null);
            Assert.That(error.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(warning, Is.Not.Null);
            Assert.That(warning.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "专用场景不在启用 Build 列表时不应显示警告");
            Assert.That(pathLabel, Is.Not.Null);
            Assert.That(pathLabel.text, Is.EqualTo(defaultPath), "窗口应显示生效的默认专用场景路径");
            Assert.That(stateLabel, Is.Not.Null);
            Assert.That(stateLabel.text, Does.Contain("进入 ACT 预览场景"), "未进入专用场景时应提示如何进入：" + stateLabel.text);

            // 只打开窗口：不建场景/目录、不切活动场景、不弄脏工作场景、不建旧预览场景。
            yield return WaitFrames(16);
            Assert.That(defaultFileExisted, Is.False, "前置：默认专用场景资产尚不存在");
            Assert.That(File.Exists(ToProjectPath(defaultPath)), Is.False, "只打开窗口不得创建专用场景资产");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(activePathBefore), "只打开窗口不得切换活动场景");
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(activeHandleBefore));
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.False, "只打开窗口不得弄脏当前工作场景");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.False);
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previewSceneCountBefore), "只打开窗口不得建立旧临时预览场景");

            _window.Close();
            _window = null;
            yield return WaitFrames(8);
            Assert.That(File.Exists(ToProjectPath(defaultPath)), Is.False, "关闭窗口也不得留下专用场景资产");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(activePathBefore));
        }

        // ------------------------------------------------------------------ 2. 设置入口：展开、非法输入红字、不打断预览

        [UnityTest]
        public IEnumerator SettingsEntry_RealClick_ExpandsInPlaceInput_InvalidApplyShowsRedError_AndLeavesEffectiveDiskAndPreviewUnchanged()
        {
            _source = CreateDedicatedStageForPreview(_dedicatedPath);
            yield return OpenWindow();
            yield return PrepareDirectPreview(0.4f);

            var root = _window.rootVisualElement;
            var settingsButton = FindByName(root, "ActPreviewSceneSettingsButton");
            var settingsRow = FindByName(root, "ActPreviewSceneSettingsRow");
            var field = FindByName(root, "ActPreviewScenePathField") as TextField;
            var apply = FindByName(root, "ActApplyPreviewScenePathButton");
            var errorLabel = FindByName(root, "ActPreviewScenePathError") as Label;
            Assert.That(field, Is.Not.Null);
            Assert.That(apply, Is.Not.Null);
            Assert.That(errorLabel, Is.Not.Null);

            var effectiveBefore = ActEditorSettings.Load().ActPreviewSceneAssetPath;
            Assert.That(effectiveBefore, Is.EqualTo(_dedicatedPath));
            var diskBefore = File.ReadAllText(ActEditorSettings.SettingsAssetPath);
            var activeBefore = SceneManager.GetActiveScene().path;
            var timeBefore = _preview.Time;
            var stateBefore = _preview.State;
            var targetBefore = _preview.Target;
            var serialBefore = _preview.RoundSerial;
            var rotationBefore = _source.transform.localEulerAngles;
            Assert.That(timeBefore, Is.EqualTo(0.4f).Within(0.02f), "前置：预览已擦洗到 0.4s");
            Assert.That(stateBefore, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(targetBefore, Is.SameAs(_source));
            Assert.That(_preview.IsRoundOpen, Is.True, "前置：擦洗中轮仍未结束");
            Assert.That(rotationBefore.z, Is.GreaterThan(10f), "前置：真实目标已被求值（Z 旋转）");
            Assert.That(((ObjectField)FindByName(root, "ActPreviewTargetField")).value, Is.SameAs(_source));

            // 真实指针点击小设置入口：就地展开输入区，回填生效路径。
            Click(settingsButton);
            yield return WaitFrames(4);
            Assert.That(settingsRow.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "点击小设置入口应在预览区就地展开输入/应用区");
            Assert.That(field.value, Is.EqualTo(effectiveBefore), "展开时应回填当前生效路径");
            Assert.That(errorLabel.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));

            // 已有同名文件夹占据路径：不是场景资产 → 红字拒绝，且生效值/磁盘/预览都不变。
            var blockedFolder = _tempFolder + "/Blocked.unity";
            AssetDatabase.CreateFolder(_tempFolder, "Blocked.unity");
            Assert.That(AssetDatabase.IsValidFolder(blockedFolder), Is.True, "夹具：同名文件夹占据 .unity 路径");
            field.value = blockedFolder;
            Click(apply);
            yield return WaitFrames(3);
            Assert.That(errorLabel.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "已存在但不是场景资产的路径应显示就地红字");
            Assert.That(errorLabel.text, Is.Not.Null.And.Not.Empty);
            Assert.That(errorLabel.text, Does.Contain("文件夹").Or.Contain("场景"), "红字应说明该路径不是可用场景：" + errorLabel.text);
            AssertRed(errorLabel, "已存在非场景资产");
            AssertUnchanged(effectiveBefore, diskBefore, activeBefore, timeBefore, stateBefore, targetBefore, serialBefore, rotationBefore, "已存在非场景资产");
            Assert.That(AssetDatabase.IsValidFolder(blockedFolder), Is.True, "拒绝时不得删除/覆盖已存在文件夹");
            Assert.That(Directory.GetFileSystemEntries(ToProjectPath(blockedFolder)).Length, Is.EqualTo(0));

            // 多种非法输入逐一应用：可读红字，生效值/磁盘/预览状态都不变。
            var invalidInputs = new[]
            {
                "", "   ", "Res/Act/Stage.unity", "Assets/../Stage.unity", "Assets/Res/Act/Stage.txt",
                "Assets/Res/Act/Stage.unity.bak", "Assets", "/Assets/Res/Stage.unity", @"C:\Work\Assets\Stage.unity",
                "assets/Res/Stage.unity"
            };
            for (var i = 0; i < invalidInputs.Length; i++)
            {
                field.value = invalidInputs[i];
                Click(apply);
                yield return WaitFrames(2);
                Assert.That(errorLabel.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "非法输入应显示就地红字：" + invalidInputs[i]);
                Assert.That(errorLabel.text, Is.Not.Null.And.Not.Empty, "非法输入应给出可读原因：" + invalidInputs[i]);
                AssertRed(errorLabel, invalidInputs[i]);
                AssertUnchanged(effectiveBefore, diskBefore, activeBefore, timeBefore, stateBefore, targetBefore, serialBefore, rotationBefore, invalidInputs[i]);
            }

            // 重新展开回填：输入框仍是用户草稿；走一次有效输入但不改路径（相同路径）也不应停止预览。
            field.value = "  " + effectiveBefore.Replace("/", "\\") + "  ";
            Click(apply);
            yield return WaitFrames(3);
            Assert.That(errorLabel.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "同一生效路径应通过校验并清除红字");
            Assert.That(field.value, Is.EqualTo(effectiveBefore), "应用后输入框应显示规范化后的生效路径");
            Assert.That(ActEditorSettings.Load().ActPreviewSceneAssetPath, Is.EqualTo(effectiveBefore));
            Assert.That(File.ReadAllText(ActEditorSettings.SettingsAssetPath), Is.EqualTo(diskBefore), "同一路径不应改写磁盘");
            Assert.That(_preview.Target, Is.SameAs(targetBefore), "未改有效路径时不应清空目标/停止预览");
            Assert.That(_preview.IsRoundOpen, Is.True, "未改有效路径时不应结束本轮");
            Assert.That(_preview.RoundSerial, Is.EqualTo(serialBefore));
            Assert.That(_preview.Time, Is.EqualTo(timeBefore).Within(0.02f));
            Assert.That(_preview.State, Is.EqualTo(stateBefore));
            Assert.That(_source.transform.localEulerAngles.z, Is.EqualTo(rotationBefore.z).Within(0.6f));
        }

        // ------------------------------------------------------------------ 3. 有效改路径：停并还原旧预览、清旧目标、只切引用

        [UnityTest]
        public IEnumerator ValidPathApply_StopsAndRestoresRunningPreview_ClearsOldTarget_PersistsPath_WithoutCreatingOrSwitching()
        {
            var oldPath = _tempFolder + "/Old/OldStage.unity";
            _source = CreateDedicatedStageForPreview(oldPath, "OldStageTarget");
            var oldBytes = File.ReadAllBytes(ToProjectPath(oldPath));

            yield return OpenWindow();
            yield return PrepareDirectPreview(0.4f);

            var root = _window.rootVisualElement;
            var oldTarget = _preview.Target;
            var oldTargetRotation = oldTarget.transform.localEulerAngles;
            Assert.That(oldTargetRotation.z, Is.GreaterThan(10f), "前置：旧预览的真实目标已被求值（Z 旋转）");

            var activeHandleBefore = SceneManager.GetActiveScene().handle;
            var activePathBefore = SceneManager.GetActiveScene().path;
            var settingsTextBefore = File.ReadAllText(ActEditorSettings.SettingsAssetPath);

            var newPath = _tempFolder + "/New/Custom Stage.unity";
            Click(FindByName(root, "ActPreviewSceneSettingsButton"));
            yield return WaitFrames(3);
            var field = (TextField)FindByName(root, "ActPreviewScenePathField");
            field.value = "  " + newPath.Replace("/", "\\") + "  ";
            Click(FindByName(root, "ActApplyPreviewScenePathButton"));
            yield return WaitFrames(6);

            // 生效值立即持久化，规范化并写回磁盘。
            Assert.That(ActEditorSettings.Load().ActPreviewSceneAssetPath, Is.EqualTo(newPath), "有效路径应规范化为工程相对路径并成为生效值");
            Assert.That(ReadPersistedScenePath(File.ReadAllText(ActEditorSettings.SettingsAssetPath)), Is.EqualTo(newPath),
                "有效新路径应立即写回 ActEditorSettings 资产");
            Assert.That(File.ReadAllText(ActEditorSettings.SettingsAssetPath), Is.Not.EqualTo(settingsTextBefore));
            ActEditorSettings.ClearCache();
            Assert.That(ActEditorSettings.Load(true).ActPreviewSceneAssetPath, Is.EqualTo(newPath), "缓存重置后应从磁盘读回新路径");

            // 旧预览：结束并还原，时间归 0、状态空闲、日志清空、旧目标清空（目标是真实对象，不被销毁但要还原）。
            Assert.That(_preview.Target, Is.Null, "改有效路径后旧目标必须清空");
            Assert.That(_preview.IsRoundOpen, Is.False, "改有效路径后旧轮必须结束");
            Assert.That(_preview.Runner, Is.Null, "改有效路径后临时 Runner 必须清理");
            Assert.That(_preview.HasBaseline, Is.False);
            Assert.That(oldTarget != null, Is.True, "真实目标对象仍保留在原场景中");
            Assert.That(oldTarget.transform.localEulerAngles.z, Is.EqualTo(0f).Within(0.6f), "改有效路径前先还原旧目标到轮初基线");
            Assert.That(oldTarget.GetComponent<ActRunner>() == null, Is.True, "旧目标上的临时 Runner 已移除");
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Idle), "改有效路径后旧预览应回到空闲");
            Assert.That(_preview.Time, Is.EqualTo(0f).Within(1e-3f), "改有效路径后时间应归 0");
            Assert.That(_preview.Events.Count, Is.EqualTo(0), "改有效路径后本轮事件日志应清空");
            Assert.That(((ObjectField)FindByName(root, "ActPreviewTargetField")).value, Is.Null, "目标字段应显示为空（旧目标失效）");
            Assert.That(ReadFloat(_window, "_playheadTime"), Is.EqualTo(0f).Within(1e-3f), "窗口播放头应回到 0");

            // 只切引用：不创建/移动/复制/删除场景，不切换活动场景，也不要求新路径在扫描根目录下。
            Assert.That(newPath.StartsWith(ActEditorSettings.Load().ActRootDirectory + "/", StringComparison.Ordinal), Is.False);
            Assert.That(File.Exists(ToProjectPath(newPath)), Is.False, "改有效路径不得创建新场景资产");
            Assert.That(Directory.Exists(ToProjectPath(_tempFolder + "/New")), Is.False, "改有效路径不得补建新目录");
            Assert.That(File.Exists(ToProjectPath(oldPath)), Is.True, "旧场景必须留在原处");
            Assert.That(File.ReadAllBytes(ToProjectPath(oldPath)), Is.EqualTo(oldBytes), "旧场景内容必须保持不变");
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(oldPath), Is.Not.Null);
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(activeHandleBefore), "改路径不得切换活动场景");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(activePathBefore));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(oldPath), Is.False, "旧路径不再被认作专用场景");
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(newPath), Is.True, "新路径应成为专用场景");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.False, "改路径不得加载/创建新场景");

            // 窗口读数：路径标签/红字/反馈/状态行同步。
            var errorLabel = (Label)FindByName(root, "ActPreviewScenePathError");
            Assert.That(errorLabel.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "有效应用后不应显示红字");
            Assert.That(((Label)FindByName(root, "ActPreviewScenePathLabel")).text, Is.EqualTo(newPath), "窗口路径标签应显示新路径");
            Assert.That(((Label)FindByName(root, "ActDedicatedSceneStateLabel")).text, Does.Contain("进入 ACT 预览场景"), "新路径未加载时状态行仍提示进入");
            var feedback = (Label)FindByName(root, "ActFeedbackLabel");
            Assert.That(feedback.text, Does.Contain("已更新并保存"), "应反馈路径已更新并保存：" + feedback.text);
            Assert.That(feedback.text, Does.Contain(newPath));
            Assert.That(ReadBool(_window, "_previewSceneSettingsExpanded"), Is.True, "应用成功后设置区保持展开，可继续修改/收起");
        }

        // ------------------------------------------------------------------ 4. 旧专用场景已加载：留在原处但不再被认作专用场景

        [UnityTest]
        public IEnumerator ChangingPath_WithOldDedicatedSceneLoaded_OldSceneStaysButLosesDedicatedIdentity_AndOldTargetIsCleared()
        {
            var oldPath = _tempFolder + "/OldLoaded/OldStage.unity";
            var targetInOldScene = CreateDedicatedStageForPreview(oldPath, "OldStageTarget");
            var oldBytes = File.ReadAllBytes(ToProjectPath(oldPath));
            var oldScene = SceneManager.GetActiveScene();
            Assert.That(oldScene.IsValid() && oldScene.isLoaded, Is.True, "夹具：旧专用场景应以 Single 打开并激活");
            var oldSceneHandle = oldScene.handle;
            var oldRoots = oldScene.GetRootGameObjects();
            var markerId = oldRoots[0].GetInstanceID();
            Assert.That(oldRoots[1], Is.SameAs(targetInOldScene), "夹具：旧专用场景第二个根是预览目标");

            yield return OpenWindow();
            Assert.That(((Label)FindByName(_window.rootVisualElement, "ActDedicatedSceneStateLabel")).text, Does.Contain("已加载并激活"),
                "窗口应显示旧专用场景已加载并激活");

            // 以旧专用场景里的真实对象跑直接预览，擦洗到 0.4s。
            Assert.That(_session.Open(_assetPath), Is.True);
            Assert.That(_preview.SetTarget(targetInOldScene), Is.True, _preview.LastActionMessage);
            Assert.That(_preview.ScrubTo(0.4f), Is.True, _preview.LastActionMessage);
            yield return WaitFrames(4);
            Assert.That(_preview.Time, Is.EqualTo(0.4f).Within(0.02f));
            Assert.That(_preview.Target, Is.SameAs(targetInOldScene));
            Assert.That(_preview.IsRoundOpen, Is.True, "前置：擦洗中轮仍未结束");
            Assert.That(targetInOldScene.transform.localEulerAngles.z, Is.GreaterThan(10f), "前置：真实目标已被求值");

            var root = _window.rootVisualElement;
            var newPath = _tempFolder + "/NewElsewhere/Stage.unity";
            Click(FindByName(root, "ActPreviewSceneSettingsButton"));
            yield return WaitFrames(3);
            ((TextField)FindByName(root, "ActPreviewScenePathField")).value = newPath;
            Click(FindByName(root, "ActApplyPreviewScenePathButton"));
            yield return WaitFrames(6);

            // 旧目标失效、旧预览结束并还原。
            Assert.That(_preview.Target, Is.Null, "旧目标必须失效/清空，不能带到新路径场景");
            Assert.That(_preview.IsRoundOpen, Is.False, "旧轮已结束");
            Assert.That(_preview.Runner, Is.Null, "临时 Runner 已清理");
            Assert.That(targetInOldScene.transform.localEulerAngles.z, Is.EqualTo(0f).Within(0.6f), "旧目标已还原到轮初基线");
            Assert.That(targetInOldScene.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(_preview.Time, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(((ObjectField)FindByName(root, "ActPreviewTargetField")).value, Is.Null);

            // 旧场景仍加载且仍是活动场景（工具不自动关闭/切走），对象与磁盘均未动，但不再被认作专用场景。
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(oldSceneHandle), "改路径不自动关闭或切走旧场景");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            Assert.That(SceneManager.GetActiveScene().GetRootGameObjects()[0].GetInstanceID(), Is.EqualTo(markerId), "旧场景对象应完整保留");
            Assert.That(File.ReadAllBytes(ToProjectPath(oldPath)), Is.EqualTo(oldBytes), "旧场景文件不得被改写");
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(oldPath), Is.False);
            Assert.That(ActPreviewSceneService.IsDedicatedScene(oldScene), Is.False, "旧路径下已加载场景不再被认作专用场景");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.False);
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.False);
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(newPath), Is.True);
            Assert.That(File.Exists(ToProjectPath(newPath)), Is.False, "改路径不得创建新场景");
            Assert.That(Directory.Exists(ToProjectPath(_tempFolder + "/NewElsewhere")), Is.False);

            var stateLabel = (Label)FindByName(root, "ActDedicatedSceneStateLabel");
            Assert.That(stateLabel.text, Does.Contain("进入 ACT 预览场景"), "旧场景失去专用身份后状态行应提示进入新专用场景：" + stateLabel.text);
            Assert.That(stateLabel.text, Does.Not.Contain("已加载并激活"));
        }

        // ------------------------------------------------------------------ 5. 进入按钮：缺失时按需创建空舞台，不写 Build 列表

        [UnityTest]
        public IEnumerator EnterButton_RealClick_CreatesMissingSceneOnce_WithOnlyPerspectiveMainCameraAndDirectionalLight_AndNoEnabledBuildEntry()
        {
            Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(_dedicatedPath, out var setError), Is.True, setError);
            ActPreviewSceneService.SaveModifiedScenesConfirmation = () => { _seamCalls++; return _seamResult; };
            _seamResult = true;
            yield return OpenWindow();

            var root = _window.rootVisualElement;
            var enter = FindByName(root, "ActEnterPreviewSceneButton");
            var buildScenesBefore = CopyBuildScenes(EditorBuildSettings.scenes);
            var activeBefore = SceneManager.GetActiveScene().path;
            Assert.That(File.Exists(ToProjectPath(_dedicatedPath)), Is.False, "前置：配置的专用场景资产尚不存在");
            Assert.That(Directory.Exists(ToProjectPath(_tempFolder + "/Dedicated")), Is.False, "前置：配置目录尚不存在");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(activeBefore));

            // 真实指针点击「进入 ACT 预览场景」。
            Click(enter);
            yield return WaitFrames(10);

            Assert.That(_seamCalls, Is.EqualTo(1), "缺失场景创建前应走一次 Unity 标准保存确认接缝");
            Assert.That(Directory.Exists(ToProjectPath(_tempFolder + "/Dedicated")), Is.True, "首次创建应补建缺失目录");
            Assert.That(File.Exists(ToProjectPath(_dedicatedPath)), Is.True, "点击进入且路径缺资产时才创建并保存场景");
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(_dedicatedPath), Is.Not.Null, "保存后应刷新导入为场景资产");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_dedicatedPath), "创建后应成为活动场景");
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.False, "保存后的新场景应为干净");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1), "应以 Single 激活新场景");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.True);
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.True);

            // 内容：仅一个启用的透视 MainCamera（带当前 URP 相机数据）+ 一个启用的方向光；无多余对象/组件。
            var scene = SceneManager.GetActiveScene();
            var roots = scene.GetRootGameObjects();
            Assert.That(roots.Length, Is.EqualTo(2), "空舞台只能有相机与方向光两个根对象");
            var cameras = new List<Camera>();
            var lights = new List<Light>();
            for (var i = 0; i < roots.Length; i++)
            {
                var r = roots[i];
                Assert.That(r.transform.childCount, Is.EqualTo(0), "空舞台不应有子对象：" + r.name);
                cameras.AddRange(r.GetComponents<Camera>());
                lights.AddRange(r.GetComponents<Light>());
                Assert.That(r.GetComponentsInChildren<Renderer>(true).Length, Is.EqualTo(0), "不应有角色/地面/克隆网格：" + r.name);
                Assert.That(r.GetComponentsInChildren<Collider>(true).Length, Is.EqualTo(0), "不应有角色/地面碰撞体：" + r.name);
                Assert.That(r.GetComponentsInChildren<Canvas>(true).Length, Is.EqualTo(0), "不应有预览事件 UI：" + r.name);
                Assert.That(r.GetComponentsInChildren<AudioListener>(true).Length, Is.EqualTo(0), "不应带额外监听器：" + r.name);
                Assert.That(r.GetComponentsInChildren<ActRunner>(true).Length, Is.EqualTo(0), "不应有 Act 专用运行时逻辑：" + r.name);
            }

            Assert.That(cameras.Count, Is.EqualTo(1), "应只有一个相机");
            Assert.That(lights.Count, Is.EqualTo(1), "应只有一个方向光");
            var camera = cameras[0];
            var light = lights[0];
            Assert.That(camera.enabled, Is.True);
            Assert.That(camera.orthographic, Is.False, "相机必须是透视相机");
            Assert.That(camera.CompareTag("MainCamera"), Is.True, "相机应作为 MainCamera");
            Assert.That(Camera.main, Is.SameAs(camera), "Camera.main 应解析到新场景相机");
            Assert.That(camera.cameraType, Is.EqualTo(CameraType.Game));
            Assert.That(light.enabled, Is.True);
            Assert.That(light.type, Is.EqualTo(LightType.Directional), "灯光必须是方向光");

            var urpType = ResolveUrpCameraDataTypeIfActivePipeline();
            if (urpType != null)
            {
                var cameraData = camera.GetComponent(urpType);
                Assert.That(cameraData, Is.Not.Null, "URP 下相机必须带 UniversalAdditionalCameraData");
                var renderType = urpType.GetProperty("renderType", BindingFlags.Instance | BindingFlags.Public);
                Assert.That(renderType.GetValue(cameraData, null).ToString(), Is.EqualTo("Base"));
            }

            // 不写入启用的 Build 场景列表；窗口显示已激活、无 Build 警告。
            Assert.That(EditorBuildSettings.scenes.Length, Is.EqualTo(buildScenesBefore.Length), "创建不得改动 Build 场景列表");
            Assert.That(EditorBuildSettings.scenes.Any(s => s.path == _dedicatedPath), Is.False, "新场景不得加入 Build 场景列表");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneInEnabledBuildList(), Is.False);
            Assert.That(FindByName(root, "ActPreviewSceneBuildWarning").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            var stateLabel = (Label)FindByName(root, "ActDedicatedSceneStateLabel");
            Assert.That(stateLabel.text, Does.Contain("已加载并激活"), "进入后状态行应显示已加载并激活：" + stateLabel.text);
            var feedback = (Label)FindByName(root, "ActFeedbackLabel");
            Assert.That(feedback.text, Does.Contain("已创建"), "应反馈已创建并进入：" + feedback.text);
            Assert.That(feedback.text, Does.Contain(_dedicatedPath));

            // 再次真实点击进入：已加载 → 只激活，不重开、不重建对象、不再弹保存确认、不重写文件。
            var rootIds = new List<int>();
            for (var i = 0; i < roots.Length; i++)
            {
                rootIds.Add(roots[i].GetInstanceID());
            }

            var bytesAfterCreate = File.ReadAllBytes(ToProjectPath(_dedicatedPath));
            var writeTimeAfterCreate = File.GetLastWriteTimeUtc(ToProjectPath(_dedicatedPath));
            _seamResult = false;
            Click(enter);
            yield return WaitFrames(8);
            Assert.That(_seamCalls, Is.EqualTo(1), "已加载场景再次进入不应再走保存确认");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_dedicatedPath));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            var rootsAgain = SceneManager.GetActiveScene().GetRootGameObjects();
            Assert.That(rootsAgain.Length, Is.EqualTo(2), "再次进入不得重复创建对象");
            for (var i = 0; i < rootsAgain.Length; i++)
            {
                Assert.That(rootIds, Does.Contain(rootsAgain[i].GetInstanceID()), "再次进入不得重建场景对象");
            }

            Assert.That(File.ReadAllBytes(ToProjectPath(_dedicatedPath)), Is.EqualTo(bytesAfterCreate), "已加载时不得重写场景文件");
            Assert.That(File.GetLastWriteTimeUtc(ToProjectPath(_dedicatedPath)), Is.EqualTo(writeTimeAfterCreate));
        }

        // ------------------------------------------------------------------ 6. 进入按钮：未加载 Single 打开、已加载只激活

        [UnityTest]
        public IEnumerator EnterButton_RealClick_ExistingNotLoadedScene_OpensWithSingle_AndLoadedSceneOnlyActivates()
        {
            var existingPath = _tempFolder + "/Existing/Stage.unity";
            CreateSavedSceneAsset(existingPath, "ExistingMarker", "ExistingSecond");
            Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(existingPath, out var setError), Is.True, setError);
            ActPreviewSceneService.SaveModifiedScenesConfirmation = () => { _seamCalls++; return _seamResult; };
            _seamResult = true;

            var bytesBefore = File.ReadAllBytes(ToProjectPath(existingPath));
            yield return OpenWindow();
            var root = _window.rootVisualElement;
            var enter = FindByName(root, "ActEnterPreviewSceneButton");
            var stateLabel = (Label)FindByName(root, "ActDedicatedSceneStateLabel");
            Assert.That(stateLabel.text, Does.Contain("未进入"), "前置：专用场景尚未加载");
            Assert.That(IsDedicatedEntryInScene(), Is.False);

            // 真实点击进入：未加载 → 走保存确认 + Single 打开并激活，原样保留既有对象（不追加空舞台对象）。
            Click(enter);
            yield return WaitFrames(10);
            Assert.That(_seamCalls, Is.EqualTo(1), "未加载场景应以 Single 打开前走保存确认");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(existingPath), "未加载场景应以 Single 打开并激活");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1), "Single 打开后只加载该场景");
            Assert.That(SceneManager.GetSceneByPath(_workScenePath).IsValid(), Is.False, "Single 打开后原工作场景应卸载");
            Assert.That(File.ReadAllBytes(ToProjectPath(existingPath)), Is.EqualTo(bytesBefore), "打开已有场景不得重写其内容");
            var loadedRoots = SceneManager.GetActiveScene().GetRootGameObjects();
            Assert.That(loadedRoots.Select(r => r.name).ToArray(), Is.EquivalentTo(new[] { "ExistingMarker", "ExistingSecond" }),
                "已有普通场景应原样打开，不追加相机/灯光");
            var dedicatedHandle = SceneManager.GetActiveScene().handle;
            var markerId = Array.Find(loadedRoots, r => r.name == "ExistingMarker").GetInstanceID();
            Assert.That(stateLabel.text, Does.Contain("已加载并激活"), "打开后状态行应显示已加载并激活：" + stateLabel.text);
            Assert.That(((Label)FindByName(root, "ActFeedbackLabel")).text, Does.Contain("已打开"), "应反馈已打开并进入");

            // 把工作场景再加进来并设为活动（专用场景保持已加载但非活动）。
            var workAgain = EditorSceneManager.OpenScene(_workScenePath, OpenSceneMode.Additive);
            Assert.That(workAgain.IsValid() && workAgain.isLoaded, Is.True);
            EditorSceneManager.SetActiveScene(workAgain);
            yield return WaitFrames(6);
            Assert.That(SceneManager.sceneCount, Is.EqualTo(2));
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_workScenePath));
            Assert.That(stateLabel.text, Does.Contain("非活动"), "已加载但非活动时状态行应提示可激活：" + stateLabel.text);

            // 再次点击进入：已加载 → 只设为活动场景；不弹确认、不重开（句柄/对象实例不变）、不卸载其他场景。
            _seamResult = false;
            Click(enter);
            yield return WaitFrames(8);
            Assert.That(_seamCalls, Is.EqualTo(1), "已加载场景只激活时不应再走保存确认");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(existingPath));
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(dedicatedHandle), "已加载场景只激活，不得重开（句柄不变）");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(2), "只激活不得卸载其他已加载场景");
            Assert.That(SceneManager.GetSceneByPath(_workScenePath).IsValid(), Is.True, "原工作场景应仍保持加载");
            var afterRoots = SceneManager.GetActiveScene().GetRootGameObjects();
            Assert.That(afterRoots.Length, Is.EqualTo(2), "只激活不得重建/追加对象");
            Assert.That(Array.Find(afterRoots, r => r.name == "ExistingMarker").GetInstanceID(), Is.EqualTo(markerId), "场景对象实例应保持不变");
            Assert.That(File.ReadAllBytes(ToProjectPath(existingPath)), Is.EqualTo(bytesBefore));
            Assert.That(stateLabel.text, Does.Contain("已加载并激活"));
        }

        // ------------------------------------------------------------------ 7. 进入时取消 Unity 标准保存确认：原样保持

        [UnityTest]
        public IEnumerator EnterButton_WhenSaveConfirmationCancelled_LeavesSceneDirtyPreviewAndStateUntouched_ThenConfirmCreates()
        {
            ActPreviewSceneService.SaveModifiedScenesConfirmation = () => { _seamCalls++; return _seamResult; };
            _seamResult = false;

            // 先在一处旧专用场景里跑直接预览（真实目标被求值、轮未结束）。
            var oldPath = _tempFolder + "/OldStage/OldStage.unity";
            _source = CreateDedicatedStageForPreview(oldPath, "OldStageTarget");
            var oldTarget = _source;
            yield return OpenWindow();
            yield return PrepareDirectPreview(0.4f);

            var root = _window.rootVisualElement;
            var enter = FindByName(root, "ActEnterPreviewSceneButton");
            Assert.That(_preview.Target, Is.SameAs(oldTarget), "前置：旧专用场景里的真实目标被驱动");
            Assert.That(oldTarget.transform.localEulerAngles.z, Is.GreaterThan(10f), "前置：目标已被求值（Z 旋转）");

            // 把生效路径改为尚不存在的 _dedicatedPath：旧轮结束并还原、旧目标清空（真实对象留在旧场景）。
            Click(FindByName(root, "ActPreviewSceneSettingsButton"));
            yield return WaitFrames(3);
            ((TextField)FindByName(root, "ActPreviewScenePathField")).value = _dedicatedPath;
            Click(FindByName(root, "ActApplyPreviewScenePathButton"));
            yield return WaitFrames(6);
            Assert.That(ActEditorSettings.Load().ActPreviewSceneAssetPath, Is.EqualTo(_dedicatedPath));
            Assert.That(_preview.Target, Is.Null, "改有效路径后旧目标清空");
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(oldTarget.transform.localEulerAngles.z, Is.EqualTo(0f).Within(0.6f), "改路径前先还原旧目标");
            Assert.That(oldTarget.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(File.Exists(ToProjectPath(_dedicatedPath)), Is.False, "改路径不创建场景");

            // 关掉不再使用的旧临时场景，回到工作场景；当前工作场景有未保存修改。
            var oldScene = SceneManager.GetSceneByPath(oldPath);
            EditorSceneManager.SaveScene(oldScene);
            // 工作场景此前被 Single 新场景卸载：重新以 Single 打开它作为活动场景（会一并卸载旧临时场景）。
            var workScene = EditorSceneManager.OpenScene(_workScenePath, OpenSceneMode.Single);
            Assert.That(workScene.IsValid() && workScene.isLoaded, Is.True, "夹具：重新打开临时工作场景");

            EditorSceneManager.MarkSceneDirty(workScene);
            yield return WaitFrames(4);
            Assert.That(workScene.isDirty, Is.True, "夹具：当前工作场景有未保存修改");
            var activeHandle = workScene.handle;
            Assert.That(_preview.IsDedicatedSceneActive, Is.False, "当前活动场景是工作场景（非专用）");
            Assert.That(_preview.Target, Is.Null);
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));

            Click(enter);
            yield return WaitFrames(8);

            Assert.That(_seamCalls, Is.EqualTo(1), "缺失场景进入前应走保存确认");
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(activeHandle), "取消后当前活动场景必须原样保持");
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.True, "取消后未保存修改与脏标记应保持原样");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            Assert.That(File.Exists(ToProjectPath(_dedicatedPath)), Is.False, "取消后不得创建专用场景");
            Assert.That(Directory.Exists(ToProjectPath(_tempFolder + "/Dedicated")), Is.False, "取消后不得补建目录");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.False);
            Assert.That(_preview.Target, Is.Null, "取消后预览状态保持原样（非专用场景不驱动任何对象）");
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(workScene.isDirty, Is.True, "取消后未保存修改仍在");
            var stateLabel = (Label)FindByName(root, "ActDedicatedSceneStateLabel");
            Assert.That(stateLabel.text, Does.Contain("未进入"), "取消后状态行仍应显示未进入");
            var feedback = (Label)FindByName(root, "ActFeedbackLabel");
            Assert.That(feedback.text, Does.Contain("未进入").Or.Contain("取消"), "取消后应有可见反馈：" + feedback.text);

            // 用户改为继续（不保存/保存）：再次点击进入成功创建并激活；不携带任何旧目标。
            _seamResult = true;
            Click(enter);
            yield return WaitFrames(10);
            Assert.That(_seamCalls, Is.EqualTo(2));
            Assert.That(File.Exists(ToProjectPath(_dedicatedPath)), Is.True, "确认后应创建专用场景");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_dedicatedPath));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            Assert.That(_preview.Target, Is.Null, "进入新场景后旧目标不得带过去");
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(_preview.IsDedicatedSceneActive, Is.True, "进入并激活后专用场景可用");
            Assert.That(stateLabel.text, Does.Contain("已加载并激活"));
        }

        // ------------------------------------------------------------------ 8. Build 启用列表提示（只读、不擅自改）

        [UnityTest]
        public IEnumerator BuildListWarning_AppearsWhenDedicatedPathAddedToEnabledBuildList_AndDisappearsWhenRemoved()
        {
            Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(_dedicatedPath, out var setError), Is.True, setError);
            yield return OpenWindow();
            var root = _window.rootVisualElement;
            var warning = (Label)FindByName(root, "ActPreviewSceneBuildWarning");
            Assert.That(warning, Is.Not.Null);
            Assert.That(warning.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "初始不在启用 Build 列表，无警告");

            // 人为把专用场景加入启用的 Build 场景列表（不是窗口/工具做的）。
            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            list.Add(new EditorBuildSettingsScene(_dedicatedPath, true));
            EditorBuildSettings.scenes = list.ToArray();
            yield return WaitFrames(8);

            Assert.That(warning.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "加入启用 Build 列表后窗口应显示可见提示");
            Assert.That(warning.text, Does.Contain(_dedicatedPath), "提示应指明哪个场景在启用 Build 列表：" + warning.text);
            Assert.That(warning.text, Does.Contain("Build").Or.Contain("构建"), "提示应说明构建风险：" + warning.text);
            Assert.That(warning.text, Does.Contain("不会自动"), "提示应说明工具不会擅自改构建设置：" + warning.text);
            Assert.That(warning.worldBound.height, Is.GreaterThanOrEqualTo(10f), "提示应有可见高度");
            Assert.That(IsDescendantOf(warning, FindByName(root, "ActPreviewBar")), Is.True, "提示应显示在预览区入口附近");

            // 工具只读提示：没有擅自移除/禁用该启用条目或改动构建设置。
            var afterAdd = EditorBuildSettings.scenes;
            Assert.That(afterAdd.Length, Is.EqualTo(list.Count), "工具不得擅自改动 Build 场景列表");
            var entry = afterAdd.FirstOrDefault(s => s.path == _dedicatedPath);
            Assert.That(entry, Is.Not.Null);
            Assert.That(entry.enabled, Is.True, "工具不得擅自禁用/移除被加入的专用场景");

            // 改成禁用条目：不算「启用列表」，提示消失。
            list[list.Count - 1] = new EditorBuildSettingsScene(_dedicatedPath, false);
            EditorBuildSettings.scenes = list.ToArray();
            yield return WaitFrames(8);
            Assert.That(warning.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "禁用条目不应触发启用列表警告");

            // 重新启用 → 提示再次出现。
            list[list.Count - 1] = new EditorBuildSettingsScene(_dedicatedPath, true);
            EditorBuildSettings.scenes = list.ToArray();
            yield return WaitFrames(8);
            Assert.That(warning.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));

            // 移除 → 提示消失，列表回到原样。
            EditorBuildSettings.scenes = CopyBuildScenes(_originalBuildScenes);
            yield return WaitFrames(8);
            Assert.That(warning.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "移除启用条目后提示应消失");
            Assert.That(warning.text, Is.Null.Or.Empty);
            Assert.That(EditorBuildSettings.scenes.Length, Is.EqualTo(_originalBuildScenes.Length));
            Assert.That(ActPreviewSceneService.IsDedicatedSceneInEnabledBuildList(), Is.False);
        }

        // ------------------------------------------------------------------ assertions helpers

        private void AssertRed(Label errorLabel, string label)
        {
            var color = errorLabel.resolvedStyle.color;
            Assert.That(color.r, Is.GreaterThan(0.8f), "非法输入红字应使用危险色（R）：" + label);
            Assert.That(color.g, Is.LessThan(0.6f), "非法输入红字应使用危险色（G）：" + label);
            Assert.That(color.b, Is.LessThan(0.6f), "非法输入红字应使用危险色（B）：" + label);
        }

        private void AssertUnchanged(string effectiveBefore, string diskBefore, string activeBefore, float timeBefore,
            ActPreviewState stateBefore, GameObject targetBefore, int serialBefore, Vector3 rotationBefore, string label)
        {
            Assert.That(ActEditorSettings.Load().ActPreviewSceneAssetPath, Is.EqualTo(effectiveBefore), "非法输入不得改变生效路径：" + label);
            Assert.That(File.ReadAllText(ActEditorSettings.SettingsAssetPath), Is.EqualTo(diskBefore), "非法输入不得写入磁盘：" + label);
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(activeBefore), "非法输入不得切换场景：" + label);
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1), "非法输入不得增减已加载场景：" + label);
            Assert.That(_preview.Target, Is.SameAs(targetBefore), "非法输入不得停止/清空正在跑的预览：" + label);
            Assert.That(_preview.IsRoundOpen, Is.True, "非法输入不得结束本轮：" + label);
            Assert.That(_preview.RoundSerial, Is.EqualTo(serialBefore), "非法输入不得换轮：" + label);
            Assert.That(_preview.State, Is.EqualTo(stateBefore), "非法输入不得改变预览状态：" + label);
            Assert.That(_preview.Time, Is.EqualTo(timeBefore).Within(0.02f), "非法输入不得改变预览时间：" + label);
            Assert.That(targetBefore.transform.localEulerAngles.z, Is.EqualTo(rotationBefore.z).Within(0.6f),
                "非法输入不得还原/写入正在驱动的真实目标：" + label);
        }

        private static bool IsDedicatedEntryInScene()
        {
            return SceneManager.GetActiveScene().path == ActEditorSettings.Load().ActPreviewSceneAssetPath;
        }

        // ------------------------------------------------------------------ fixture / window helpers

        private void Click(VisualElement target)
        {
            Assert.That(target, Is.Not.Null, "Click: target is null");
            var center = target.worldBound.center;
            SendDown(target, center.x, center.y);
            SendUp(target, center.x, center.y);
        }

        private static void SendDown(VisualElement target, float x, float y)
        {
            target.SendEvent(NewPointerEvent(typeof(PointerDownEvent), 0, x, y));
        }

        private static void SendUp(VisualElement target, float x, float y)
        {
            target.SendEvent(NewPointerEvent(typeof(PointerUpEvent), 0, x, y));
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

        private static IEnumerator WaitFrames(int count)
        {
            for (var i = 0; i < count; i++)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }
        }

        private static IEnumerator WaitUntil(Func<bool> condition, int maxFrames)
        {
            for (var i = 0; i < maxFrames; i++)
            {
                if (condition())
                {
                    yield break;
                }

                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            Assert.Fail("等待条件超时（" + maxFrames + " 帧）");
        }

        /// <summary>打开新的真实 ActEditorWindow 并等到 UI 布局完成（1080×620 最小窗口）。</summary>
        private IEnumerator OpenWindow()
        {
            _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
            _window.Show();
            _window.ShowTab();
            EditorApplication.QueuePlayerLoopUpdate();
            var pos = _window.position;
            _window.position = new Rect(pos.x, pos.y, 1080f, 620f);

            VisualElement root = null;
            VisualElement ruler = null;
            for (var i = 0; i < 300; i++)
            {
                _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
                root = _window.rootVisualElement;
                ruler = ReadField(_window, "_rulerCanvas") as VisualElement;
                if (root != null && root.panel != null && ruler != null && ruler.panel != null &&
                    ruler.worldBound.width > 100f && FindByName(root, "ActSidebarTabs") != null &&
                    FindByName(root, "ActEnterPreviewSceneButton") != null)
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

        /// <summary>
        /// 在当前活动专用场景里创建已保存的场景资产（含 OldMarker 与预览目标根）、登记为生效专用路径并保持激活；
        /// 返回专用场景里的真实目标对象。
        /// </summary>
        private GameObject CreateDedicatedStageForPreview(string scenePath, string targetRootName = "StageTarget")
        {
            EnsureAssetFolder(scenePath.Substring(0, scenePath.LastIndexOf('/')));
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var marker = new GameObject("OldMarker");
            SceneManager.MoveGameObjectToScene(marker, scene);
            var target = new GameObject(targetRootName);
            SceneManager.MoveGameObjectToScene(target, scene);
            Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True, "夹具：无法保存临时专用场景");
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath), Is.Not.Null, "夹具：临时专用场景应已登记为场景资产");
            Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(scenePath, out var setError), Is.True, setError);
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.True, "夹具：专用场景应已加载并激活");
            return target;
        }

        /// <summary>用 07 直接预览控制器跑一轮：选定真实目标并擦洗到目标时刻（Paused、真实目标已旋转、轮未结束）。</summary>
        private IEnumerator PrepareDirectPreview(float time)
        {
            Assert.That(_session.Open(_assetPath), Is.True, "session.Open 测试 Act 失败");
            yield return WaitFrames(4);
            Assert.That(_preview.IsDedicatedSceneActive, Is.True,
                "前置：活动场景应为专用 ACT 场景：state=" + _preview.State + " disposed=" + _preview.IsDisposed +
                " gate=" + _preview.GateReason + " problems=" + _preview.Problems.Count +
                " isPlaying=" + EditorApplication.isPlaying + " isCompiling=" + EditorApplication.isCompiling);
            Assert.That(_preview.SetTarget(_source), Is.True, "预览目标选择失败：" + _preview.LastActionMessage);
            Assert.That(_preview.ScrubTo(time), Is.True, "预览擦洗失败：" + _preview.LastActionMessage);
            yield return WaitUntil(() => Mathf.Abs(_preview.Time - time) < 0.02f && _preview.State == ActPreviewState.Paused, 120);
            yield return WaitFrames(6);
            Assert.That(_preview.Target, Is.SameAs(_source), "预览目标是场景里的真实对象");
            Assert.That(_preview.IsRoundOpen, Is.True, "擦洗开启了本轮");
            Assert.That(_preview.HasBaseline, Is.True);
            Assert.That(_preview.Time, Is.EqualTo(time).Within(0.02f));
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(_source.name.EndsWith("Clone", StringComparison.Ordinal), Is.False, "真实目标未被改名/克隆");
        }

        private static void CloseExistingWindows()
        {
            var existing = Resources.FindObjectsOfTypeAll<ActEditorWindow>();
            for (var i = 0; i < existing.Length; i++)
            {
                if (existing[i] != null)
                {
                    existing[i].Close();
                }
            }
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

        private static float ReadFloat(object target, string name)
        {
            return (float)ReadField(target, name);
        }

        private static VisualElement findChild(VisualElement parent, string name)
        {
            if (parent == null)
            {
                return null;
            }

            return FindByName(parent, name);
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

            var current = element.parent;
            while (current != null)
            {
                if (ReferenceEquals(current, ancestor))
                {
                    return true;
                }

                current = current.parent;
            }

            return false;
        }

        private static EditorBuildSettingsScene[] CopyBuildScenes(EditorBuildSettingsScene[] scenes)
        {
            if (scenes == null)
            {
                return new EditorBuildSettingsScene[0];
            }

            var copy = new EditorBuildSettingsScene[scenes.Length];
            for (var i = 0; i < scenes.Length; i++)
            {
                var scene = scenes[i];
                copy[i] = scene == null ? null : new EditorBuildSettingsScene(scene.path, scene.enabled);
            }

            return copy;
        }

        private static string ToProjectPath(string projectRelativePath)
        {
            return projectRelativePath.Replace('/', Path.DirectorySeparatorChar);
        }

        private static Type ResolveUrpCameraDataTypeIfActivePipeline()
        {
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            if (pipeline == null || pipeline.GetType().FullName.IndexOf("Universal", StringComparison.Ordinal) < 0)
            {
                return null;
            }

            return Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime", false);
        }

        private static void EnsureAssetFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            var parent = folder.Substring(0, folder.LastIndexOf('/'));
            var name = folder.Substring(folder.LastIndexOf('/') + 1);
            if (!AssetDatabase.IsValidFolder(parent))
            {
                EnsureAssetFolder(parent);
            }

            AssetDatabase.CreateFolder(parent, name);
        }

        private static void CreateSavedSceneAsset(string scenePath, params string[] rootNames)
        {
            EnsureAssetFolder(scenePath.Substring(0, scenePath.LastIndexOf('/')));
            var activeBefore = SceneManager.GetActiveScene().handle;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            Assert.That(scene.IsValid(), Is.True, "夹具：无法创建临时附加场景");
            for (var i = 0; i < rootNames.Length; i++)
            {
                var go = new GameObject(rootNames[i]);
                SceneManager.MoveGameObjectToScene(go, scene);
            }

            Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True, "夹具：无法保存临时场景");
            Assert.That(EditorSceneManager.CloseScene(scene, true), Is.True);

            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var candidate = SceneManager.GetSceneAt(i);
                if (candidate.IsValid() && candidate.isLoaded && candidate.handle == activeBefore && SceneManager.GetActiveScene().handle != activeBefore)
                {
                    EditorSceneManager.SetActiveScene(candidate);
                    break;
                }
            }

            // 该临时场景已 CloseScene；SaveScene 已把它登记进 AssetDatabase，不需要再重导入。
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath), Is.Not.Null, "夹具：临时场景资产未导入");
        }

        /// <summary>从设置资产 YAML 读回落盘的 actPreviewScenePath（按 YAML 普通标量折行规则拼回续行）。</summary>
        private static string ReadPersistedScenePath(string assetText)
        {
            var lines = assetText.Replace("\r\n", "\n").Split('\n');
            var builder = new System.Text.StringBuilder();
            var capturing = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (!capturing)
                {
                    const string prefix = "  actPreviewScenePath:";
                    if (line.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        builder.Append(line.Substring(prefix.Length).Trim());
                        capturing = true;
                    }

                    continue;
                }

                if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
                {
                    var continuation = line.Trim();
                    if (continuation.Length > 0)
                    {
                        if (builder.Length > 0)
                        {
                            builder.Append(' ');
                        }

                        builder.Append(continuation);
                    }

                    continue;
                }

                break;
            }

            return builder.Length == 0 ? null : builder.ToString();
        }
    }
}
