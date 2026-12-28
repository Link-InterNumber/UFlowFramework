using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Ticket 06：项目级专用 ACT 场景路径配置的 EditMode 覆盖——默认值、旧资产缺字段/空白回退、有效输入规范化与
    /// 立即落盘、非法输入与「已存在但不是场景资产」拒绝且不改生效值/磁盘、改路径不创建/移动/删除/切换场景。
    /// 所有用例结束时把真实设置资产原样恢复（测试通过 Unity API 操作设置；仅临时旧格式夹具由测试夹具本身去掉字段）。
    /// </summary>
    [TestFixture]
    public class ActEditorPreviewSceneSettingsTests
    {
        private const string DefaultPath = "Assets/Res/Act/ActPreview.unity";

        private string _tempFolder;
        private string _workScenePath;
        private string _savedSettingsText;
        private string _originalScenePath;
        private string _originalActiveScenePath;
        private string _baselineActiveScenePath;
        private ActEditorSettings _settings;
        private bool _hadUntitledBaseline;

        [SetUp]
        public void SetUp()
        {
            Selection.activeObject = null;
            _savedSettingsText = File.ReadAllText(ActEditorSettings.SettingsAssetPath);
            ActEditorSettings.ClearCache();
            _settings = ActEditorSettings.Load(true);
            _originalScenePath = _settings.ActPreviewSceneAssetPath;
            var active = SceneManager.GetActiveScene();
            _originalActiveScenePath = active.path;
            _hadUntitledBaseline = string.IsNullOrEmpty(_originalActiveScenePath);

            _tempFolder = "Assets/__ActPreviewSceneSettingsTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_tempFolder));

            // 改用已保存的临时工作场景作为活动场景：基线是未命名未保存场景时不能 Additive 新建临时场景夹具。
            _workScenePath = _tempFolder + "/Work.unity";
            var work = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var marker = new GameObject("WorkMarker");
            SceneManager.MoveGameObjectToScene(marker, work);
            Assert.That(EditorSceneManager.SaveScene(work, _workScenePath), Is.True, "夹具：无法保存临时工作场景");
            // 不要对刚保存、仍在打开的活动场景做 ImportAsset/ForceUpdate：Unity 会把它当作「外部修改」并弹出
            // 「The open scene(s) have been modified externally」模态。SaveScene 已经把场景登记进 AssetDatabase。
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(_workScenePath), Is.Not.Null, "夹具：临时工作场景应已登记为场景资产");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_workScenePath));
            _baselineActiveScenePath = _workScenePath;
            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(DefaultPath), "前置：测试开始时生效场景路径为默认值");
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject = null;
            SaveDirtyTestSceneBeforeSwitching();
            try
            {
                if (!_hadUntitledBaseline && File.Exists(_originalActiveScenePath))
                {
                    EditorSceneManager.OpenScene(_originalActiveScenePath, OpenSceneMode.Single);
                }
                else
                {
                    EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
                }
            }
            catch (Exception)
            {
                // 下面统一断言恢复情况。
            }

            try
            {
                if (AssetDatabase.IsValidFolder(_tempFolder))
                {
                    AssetDatabase.DeleteAsset(_tempFolder);
                }

                AssetDatabase.Refresh();
            }
            catch (Exception)
            {
                // 清理临时夹具。
            }

            try
            {
                // 恢复开工前设置资产原文（包括「旧资产没有场景路径字段」这一开工状态），不把测试改动留在工程设置里。
                File.WriteAllText(ActEditorSettings.SettingsAssetPath, _savedSettingsText);
                AssetDatabase.ImportAsset(ActEditorSettings.SettingsAssetPath, ImportAssetOptions.ForceUpdate);
                ActEditorSettings.ClearCache();
                ActEditorSettings.Load(true);
            }
            catch (Exception)
            {
                // 下面统一断言恢复结果。
            }

            Assert.That(File.ReadAllText(ActEditorSettings.SettingsAssetPath), Is.EqualTo(_savedSettingsText),
                "TearDown 必须把 ActEditorSettings.asset 原样恢复");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_originalActiveScenePath), "设置路径不得切换活动场景");
        }

        /// <summary>切场景前把测试弄脏的临时场景存到临时路径（随后整目录删除），避免 TearDown 触发 Unity 保存确认模态。</summary>
        private void SaveDirtyTestSceneBeforeSwitching()
        {
            try
            {
                var active = SceneManager.GetActiveScene();
                if (!active.IsValid() || !active.isLoaded || !active.isDirty)
                {
                    return;
                }

                if (string.IsNullOrEmpty(active.path))
                {
                    EditorSceneManager.SaveScene(active, _workScenePath);
                }
                else if (active.path.StartsWith(_tempFolder + "/", StringComparison.Ordinal))
                {
                    EditorSceneManager.SaveScene(active);
                }
            }
            catch (Exception)
            {
                // 尽力而为。
            }
        }

        // ------------------------------------------------------------------ 默认值 / 只读属性 / 序列化字段

        [Test]
        public void ConstantsAndFreshInstance_DefaultToDedicatedActPreviewScenePath()
        {
            Assert.That(ActEditorSettings.DefaultActPreviewScenePath, Is.EqualTo(DefaultPath));
            Assert.That(ActPreviewScenePath.DefaultScenePath, Is.EqualTo(ActEditorSettings.DefaultActPreviewScenePath));
            Assert.That(ActEditorSettings.DefaultActPreviewScenePath, Does.StartWith("Assets/"));
            Assert.That(ActEditorSettings.DefaultActPreviewScenePath, Does.EndWith(".unity"));

            var fresh = ScriptableObject.CreateInstance<ActEditorSettings>();
            try
            {
                Assert.That(fresh.ActPreviewSceneAssetPath, Is.EqualTo(DefaultPath));
                var property = typeof(ActEditorSettings).GetProperty("ActPreviewSceneAssetPath");
                Assert.That(property, Is.Not.Null, "ActEditorSettings 应暴露只读场景路径属性 ActPreviewSceneAssetPath");
                Assert.That(property.CanWrite, Is.False, "场景路径属性应为只读（修改必须走有校验的入口）");
                var serialized = new SerializedObject(fresh);
                var field = serialized.FindProperty("actPreviewScenePath");
                Assert.That(field, Is.Not.Null, "ActEditorSettings 应序列化 actPreviewScenePath 字段");
                Assert.That(field.stringValue, Is.EqualTo(DefaultPath));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(fresh);
            }
        }

        [Test]
        public void ProjectSettingsAsset_LoadsDefaultScenePath_WithoutRequiringMigration()
        {
            Assert.That(_settings, Is.Not.Null);
            Assert.That(AssetDatabase.GetAssetPath(_settings), Is.EqualTo(ActEditorSettings.SettingsAssetPath));
            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(DefaultPath));
            Assert.That(_originalScenePath, Is.EqualTo(DefaultPath));
            Assert.That(EditorUtility.IsDirty(_settings), Is.False, "仅加载设置不应把设置资产标脏");

            var serialized = new SerializedObject(_settings);
            var field = serialized.FindProperty("actPreviewScenePath");
            Assert.That(field, Is.Not.Null, "即使旧资产缺字段，Unity API 仍应能读到场景路径序列化属性");
            Assert.That(field.stringValue, Is.EqualTo(DefaultPath), "旧资产缺字段时序列化属性按默认值解释");

            var reloaded = ActEditorSettings.Load(true);
            Assert.That(reloaded.ActPreviewSceneAssetPath, Is.EqualTo(DefaultPath));
        }

        // ------------------------------------------------------------------ 旧资产缺字段 / 空白回退默认

        [Test]
        public void OldSettingsAssetWithoutScenePathField_FallsBackToDefault_AndIsNotRewrittenOnLoad()
        {
            var oldAssetPath = CreateTempSettingsAsset("OldSettings.asset");
            StripScenePathField(oldAssetPath);
            var textAfterStrip = File.ReadAllText(oldAssetPath);
            Assert.That(textAfterStrip.Contains("actPreviewScenePath"), Is.False, "夹具：旧格式资产不含 actPreviewScenePath 字段");
            Assert.That(textAfterStrip.Contains(ActEditorSettings.DefaultRootDirectory), Is.True, "夹具：旧格式资产仍保留原根目录字段");

            var loaded = AssetDatabase.LoadAssetAtPath<ActEditorSettings>(oldAssetPath);
            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded.ActPreviewSceneAssetPath, Is.EqualTo(DefaultPath), "缺字段旧资产应按默认场景路径解释");
            Assert.That(loaded.ActRootDirectory, Is.EqualTo(ActEditorSettings.DefaultRootDirectory));
            Assert.That(EditorUtility.IsDirty(loaded), Is.False, "仅加载旧资产不得把它标脏");
            Assert.That(File.ReadAllText(oldAssetPath), Is.EqualTo(textAfterStrip), "仅加载旧资产不得回写场景路径字段");
        }

        [Test]
        public void OldSettingsAssetWithoutScenePathField_FirstValidPathChange_WritesFieldAndPersists()
        {
            var oldAssetPath = CreateTempSettingsAsset("OldSettingsWrite.asset");
            StripScenePathField(oldAssetPath);
            var loaded = AssetDatabase.LoadAssetAtPath<ActEditorSettings>(oldAssetPath);
            Assert.That(loaded.ActPreviewSceneAssetPath, Is.EqualTo(DefaultPath));

            var target = _tempFolder + "/Scenes/Custom Stage.unity";
            Assert.That(loaded.TrySetActPreviewScenePath(target, out var error), Is.True, error);
            Assert.That(error, Is.Null.Or.Empty);
            Assert.That(loaded.ActPreviewSceneAssetPath, Is.EqualTo(target));

            var text = File.ReadAllText(oldAssetPath);
            Assert.That(ReadPersistedScenePath(text), Is.EqualTo(target), "有效改路径应立即写回设置资产");

            AssetDatabase.ImportAsset(oldAssetPath, ImportAssetOptions.ForceUpdate);
            var reloaded = AssetDatabase.LoadAssetAtPath<ActEditorSettings>(oldAssetPath);
            Assert.That(reloaded.ActPreviewSceneAssetPath, Is.EqualTo(target), "写回后的路径应能从资产重新读出");
        }

        [Test]
        public void BlankScenePathFieldInAsset_FallsBackToDefault_WithoutBeingRewrittenOnLoad()
        {
            var assetPath = CreateTempSettingsAsset("BlankSettings.asset");
            var loaded = AssetDatabase.LoadAssetAtPath<ActEditorSettings>(assetPath);
            var serialized = new SerializedObject(loaded);
            var field = serialized.FindProperty("actPreviewScenePath");
            Assert.That(field, Is.Not.Null);
            field.stringValue = "   ";
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            var text = File.ReadAllText(assetPath);

            ActEditorSettings.ClearCache();
            var reloaded = AssetDatabase.LoadAssetAtPath<ActEditorSettings>(assetPath);
            Assert.That(reloaded.ActPreviewSceneAssetPath, Is.EqualTo(DefaultPath), "空白字段应按默认场景路径解释");
            Assert.That(File.ReadAllText(assetPath), Is.EqualTo(text), "空白字段只在改路径时才应写回，解读默认值不得回写");
            Assert.That(EditorUtility.IsDirty(reloaded), Is.False);
        }

        // ------------------------------------------------------------------ 有效修改：规范化、立即持久化、不建/不切

        [Test]
        public void ValidPath_IsNormalizedPersistedImmediately_AndSurvivesCacheReset()
        {
            var expected = _tempFolder + "/Stages/Act Preview.unity";
            var input = "  " + expected.Replace("/", "\\") + "/  ";

            Assert.That(_settings.TrySetActPreviewScenePath(input, out var error), Is.True, error);
            Assert.That(error, Is.Null.Or.Empty);
            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(expected), "反斜杠/重复分隔符/首尾空白应规范化为工程相对路径");

            var text = File.ReadAllText(ActEditorSettings.SettingsAssetPath);
            Assert.That(ReadPersistedScenePath(text), Is.EqualTo(expected), "有效新路径必须立即写回设置资产（规范化后的工程相对路径）");

            var reloaded = ActEditorSettings.Load(true);
            Assert.That(reloaded.ActPreviewSceneAssetPath, Is.EqualTo(expected), "缓存重置后应从磁盘读回新路径");

            // 改配置本身不创建目录/场景、不切活动场景。
            Assert.That(File.Exists(ToProjectPath(expected)), Is.False, "改路径不得创建场景资产");
            Assert.That(Directory.Exists(ToProjectPath(_tempFolder + "/Stages")), Is.False, "改路径不得补建目录（首次进入创建时才补建）");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_baselineActiveScenePath), "改路径不得切换活动场景");
            Assert.That(EditorUtility.IsDirty(_settings), Is.False, "保存后设置资产不应保持脏");
        }

        [Test]
        public void ValidPathOutsideScanRoot_IsAccepted_AndDoesNotMoveCopyOrDeleteOldScene()
        {
            var scanRoot = _settings.ActRootDirectory;
            var oldScenePath = _tempFolder + "/Stages/OldStage.unity";
            CreateSavedSceneAsset(oldScenePath, "OldStageMarker");
            var oldBytes = File.ReadAllBytes(ToProjectPath(oldScenePath));

            Assert.That(_settings.TrySetActPreviewScenePath(oldScenePath, out var error), Is.True, error);
            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(oldScenePath));

            var newScenePath = _tempFolder + "/Elsewhere/New Stage.unity";
            Assert.That(newScenePath.StartsWith(scanRoot + "/", StringComparison.Ordinal), Is.False, "夹具：新路径不位于 Act 扫描根目录下");
            Assert.That(_settings.TrySetActPreviewScenePath(newScenePath, out error), Is.True, error);

            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(newScenePath));
            Assert.That(File.Exists(ToProjectPath(oldScenePath)), Is.True, "改路径不得移动或删除旧场景文件");
            Assert.That(File.ReadAllBytes(ToProjectPath(oldScenePath)), Is.EqualTo(oldBytes), "改路径不得修改旧场景内容");
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(oldScenePath), Is.Not.Null, "旧场景仍是可加载的普通场景资产");
            Assert.That(File.Exists(ToProjectPath(newScenePath)), Is.False, "改路径不得创建新场景");
            Assert.That(Directory.Exists(ToProjectPath(_tempFolder + "/Elsewhere")), Is.False, "改路径不得创建新目录");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_baselineActiveScenePath), "改路径不得切换活动场景");

            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(oldScenePath), Is.False, "旧路径改完后不应再被认作专用场景");
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(newScenePath), Is.True, "新路径应成为生效的专用场景路径");
        }

        [Test]
        public void SameEffectivePath_ReturnsTrue_WithoutRewritingDisk()
        {
            var target = _tempFolder + "/Stages/Same.unity";
            Assert.That(_settings.TrySetActPreviewScenePath(target, out var error), Is.True, error);
            var before = File.ReadAllText(ActEditorSettings.SettingsAssetPath);

            Assert.That(_settings.TrySetActPreviewScenePath("  " + target.Replace("/", "\\") + "  ", out error), Is.True, error);
            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(target));
            Assert.That(File.ReadAllText(ActEditorSettings.SettingsAssetPath), Is.EqualTo(before));
        }

        // ------------------------------------------------------------------ 非法输入：报错、生效值与磁盘不变

        [Test]
        public void InvalidInputs_AreRejectedWithReadableReason_AndLeaveEffectiveValueAndDiskUnchanged()
        {
            Assert.That(_settings.TrySetActPreviewScenePath(_tempFolder + "/Stages/Before.unity", out var setupError), Is.True, setupError);
            var beforePath = _settings.ActPreviewSceneAssetPath;
            var beforeText = File.ReadAllText(ActEditorSettings.SettingsAssetPath);
            var shouldNotExistFolder = "Assets/__ActPreviewSceneSettingsTests_ShouldNotExist_" + Guid.NewGuid().ToString("N");

            var invalidInputs = new[]
            {
                null, "", "   ", "\t\r\n",
                "Res/Act/Stage.unity",
                "ProjectSettings/Stage.unity",
                "AssetsExtra/Stage.unity",
                "assets/Res/Act/Stage.unity",
                "/Assets/Res/Act/Stage.unity",
                @"\Assets\Res\Act\Stage.unity",
                @"\\server\share\Assets\Stage.unity",
                "C:/Work/ThiefHero/Assets/Res/Act/Stage.unity",
                @"C:\Work\ThiefHero\Assets\Stage.unity",
                "Assets/../Stage.unity",
                "Assets/Res/../Stage.unity",
                "../Assets/Stage.unity",
                "Assets/Res/Act/Stage.txt",
                "Assets/Res/Act/Stage",
                "Assets/Res/Act/Stage.scene",
                "Assets/Res/Act/Stage.UNITY",
                "Assets/Res/Act/Stage.unity.bak",
                "Assets/Res/Act/.unity",
                "Assets/Res/Act/Stage?.unity",
                "Assets/Res/Act/Stage|Name.unity",
                "Assets/Res/Act/Stage.unity:stream",
                "Assets",
                "Assets/",
                "Assets//",
                shouldNotExistFolder + "/Stage.txt"
            };

            foreach (var input in invalidInputs)
            {
                var accepted = _settings.TrySetActPreviewScenePath(input, out var error);
                var label = input == null ? "<null>" : input.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
                Assert.That(accepted, Is.False, "应拒绝非法输入：" + label);
                Assert.That(error, Is.Not.Null.And.Not.Empty, "应给出可读原因：" + label);
                Assert.That(error, Does.Contain("场景").Or.Contain("路径").Or.Contain("Assets"), "原因应可读并指向路径问题（" + label + "）：" + error);
                Assert.That(error.Trim(), Is.EqualTo(error), "原因不应带首尾空白：" + label);
                Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(beforePath), "非法输入不得改变生效值：" + label);
                Assert.That(File.ReadAllText(ActEditorSettings.SettingsAssetPath), Is.EqualTo(beforeText), "非法输入不得写入磁盘：" + label);
                Assert.That(EditorUtility.IsDirty(_settings), Is.False, "非法输入不得标脏设置资产：" + label);
            }

            Assert.That(AssetDatabase.IsValidFolder(shouldNotExistFolder), Is.False, "非法输入不得创建目录");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_baselineActiveScenePath), "非法输入不得切换场景");
        }

        [Test]
        public void ExistingFolderAtScenePath_IsRejected_AndNotOverwrittenOrUsed()
        {
            var folderScenePath = _tempFolder + "/Blocked/Stage.unity";
            AssetDatabase.CreateFolder(_tempFolder, "Blocked");
            AssetDatabase.CreateFolder(_tempFolder + "/Blocked", "Stage.unity");
            Assert.That(AssetDatabase.IsValidFolder(folderScenePath), Is.True, "夹具：路径被同名文件夹占据");

            var beforePath = _settings.ActPreviewSceneAssetPath;
            var beforeText = File.ReadAllText(ActEditorSettings.SettingsAssetPath);

            Assert.That(_settings.TrySetActPreviewScenePath(folderScenePath, out var error), Is.False, "已存在同名文件夹不是场景资产，必须拒绝");
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(error, Does.Contain("文件夹").Or.Contain("场景"), "原因应说明该路径不是可用场景资产：" + error);
            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(beforePath));
            Assert.That(File.ReadAllText(ActEditorSettings.SettingsAssetPath), Is.EqualTo(beforeText));
            Assert.That(AssetDatabase.IsValidFolder(folderScenePath), Is.True, "拒绝时不得删除/覆盖已存在文件夹");
            Assert.That(Directory.GetFileSystemEntries(ToProjectPath(folderScenePath)).Length, Is.EqualTo(0), "拒绝时不得改写该目录内容");

            Assert.That(ActEditorSettings.TryValidateActPreviewScenePath(folderScenePath, out var normalized, out var validateError), Is.False);
            Assert.That(normalized, Is.Null);
            Assert.That(validateError, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void ExistingUnimportedFileAtScenePath_IsRejected_AndContentUntouched()
        {
            var rawPath = _tempFolder + "/NotImported.unity";
            File.WriteAllText(ToProjectPath(rawPath), "raw file that is not a unity scene asset");
            Assert.That(File.Exists(ToProjectPath(rawPath)), Is.True, "夹具：路径已有磁盘文件（尚未导入为场景资产）");

            var beforePath = _settings.ActPreviewSceneAssetPath;
            var beforeText = File.ReadAllText(ActEditorSettings.SettingsAssetPath);

            Assert.That(_settings.TrySetActPreviewScenePath(rawPath, out var error), Is.False, "已存在但不是场景资产的路径必须拒绝");
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(error, Does.Contain("场景").Or.Contain("资产"), "原因应说明该路径不是可用场景资产：" + error);
            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(beforePath));
            Assert.That(File.ReadAllText(ActEditorSettings.SettingsAssetPath), Is.EqualTo(beforeText));
            Assert.That(File.ReadAllText(ToProjectPath(rawPath)), Is.EqualTo("raw file that is not a unity scene asset"), "拒绝时不得覆盖已存在文件");
        }

        [Test]
        public void ExistingValidSceneAssetAtPath_IsAccepted_NotRewritten()
        {
            var scenePath = _tempFolder + "/Existing/Stage.unity";
            CreateSavedSceneAsset(scenePath, "Marker");
            var bytesBefore = File.ReadAllBytes(ToProjectPath(scenePath));

            Assert.That(_settings.TrySetActPreviewScenePath(scenePath, out var error), Is.True, error);
            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(scenePath));
            Assert.That(ReadPersistedScenePath(File.ReadAllText(ActEditorSettings.SettingsAssetPath)), Is.EqualTo(scenePath));
            Assert.That(File.ReadAllBytes(ToProjectPath(scenePath)), Is.EqualTo(bytesBefore), "改路径指向已有场景不得改写其文件");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_baselineActiveScenePath));
        }

        // ------------------------------------------------------------------ fixture helpers

        private string CreateTempSettingsAsset(string fileName)
        {
            var path = _tempFolder + "/" + fileName;
            var instance = ScriptableObject.CreateInstance<ActEditorSettings>();
            AssetDatabase.CreateAsset(instance, path);
            AssetDatabase.SaveAssets();
            return path;
        }

        private static void StripScenePathField(string assetPath)
        {
            var lines = File.ReadAllLines(assetPath);
            var kept = new List<string>();
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("actPreviewScenePath:", StringComparison.Ordinal))
                {
                    continue;
                }

                kept.Add(lines[i]);
            }

            Assert.That(kept.Count, Is.EqualTo(lines.Length - 1), "夹具：应恰好去掉一行 actPreviewScenePath");
            File.WriteAllLines(assetPath, kept.ToArray());
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        }

        private static string ToProjectPath(string projectRelativePath)
        {
            return projectRelativePath.Replace('/', Path.DirectorySeparatorChar);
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

            var original = FindLoadedSceneByHandle(activeBefore);
            if (original.IsValid() && original.isLoaded && SceneManager.GetActiveScene().handle != activeBefore)
            {
                EditorSceneManager.SetActiveScene(original);
            }

            // 该临时场景已 CloseScene；SaveScene 已把它登记进 AssetDatabase，不需要再重导入。
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath), Is.Not.Null, "夹具：临时场景资产未导入");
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

        /// <summary>
        /// 从设置资产 YAML 读回落盘的 actPreviewScenePath（Unity 会把长字符串折行成带缩进的续行；按 YAML 普通标量折叠规则拼回）。
        /// 仅用于断言测试通过 Unity API 保存后磁盘上的实际值。
        /// </summary>
        private static string ReadPersistedScenePath(string assetText)
        {
            var lines = assetText.Replace("\r\n", "\n").Split('\n');
            var builder = new StringBuilder();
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

        private static Scene FindLoadedSceneByHandle(int handle)
        {
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.IsValid() && scene.isLoaded && scene.handle == handle)
                {
                    return scene;
                }
            }

            return default(Scene);
        }
    }
}
