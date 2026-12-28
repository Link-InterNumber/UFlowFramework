using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Ticket 06：编辑器侧专用 ACT 场景服务（<see cref="ActPreviewSceneService"/>）的 EditMode 覆盖——
    /// 资产层路径校验；缺失时按需创建空舞台（仅 Main Camera + 方向光、透视、当前 URP 可渲染、不写 Build 列表）；
    /// 已加载只激活不重开；未加载时标准保存确认 + Single 打开；取消不改任何状态；Build 列表只读提示；
    /// 以及给 07+ 的专用场景查询 API。
    /// 每个用例用临时工作场景与临时专用场景路径，TearDown 还原活动场景、设置资产原文与 Build 列表并删除临时资产。
    /// </summary>
    [TestFixture]
    public class ActPreviewSceneServiceTests
    {
        private const string UrpCameraDataTypeName = "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData";
        private const string UrpRuntimeAssemblyName = "Unity.RenderPipelines.Universal.Runtime";
        private const string DefaultPath = "Assets/Res/Act/ActPreview.unity";

        private string _tempFolder;
        private string _workScenePath;
        private string _dedicatedPath;
        private string _savedSettingsText;
        private string _originalActiveScenePath;
        private EditorBuildSettingsScene[] _originalBuildScenes;
        private ActEditorSettings _settings;
        private bool _hadUntitledBaseline;

        [SetUp]
        public void SetUp()
        {
            Selection.activeObject = null;
            CloseOpenActEditorWindows();

            _savedSettingsText = File.ReadAllText(ActEditorSettings.SettingsAssetPath);
            _originalBuildScenes = CopyBuildScenes(EditorBuildSettings.scenes);
            ActEditorSettings.ClearCache();
            _settings = ActEditorSettings.Load(true);

            var active = SceneManager.GetActiveScene();
            _originalActiveScenePath = active.path;
            _hadUntitledBaseline = string.IsNullOrEmpty(_originalActiveScenePath);

            _tempFolder = "Assets/__ActPreviewSceneServiceTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_tempFolder));

            // 用临时工作场景（Single 打开）作为每个用例的起点，避免依赖/改动工程已有场景。
            _workScenePath = _tempFolder + "/Work.unity";
            var work = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var marker = new GameObject("WorkMarker");
            SceneManager.MoveGameObjectToScene(marker, work);
            Assert.That(EditorSceneManager.SaveScene(work, _workScenePath), Is.True, "夹具：无法保存临时工作场景");
            // 不要对刚保存、仍在打开的活动场景做 ImportAsset/ForceUpdate：Unity 会把它当作「外部修改」并弹出
            // 「The open scene(s) have been modified externally」模态。SaveScene 已经把场景登记进 AssetDatabase。
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(_workScenePath), Is.Not.Null, "夹具：临时工作场景应已登记为场景资产");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_workScenePath));
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.False);

            Assert.That(_settings.TrySetActPreviewScenePath(_tempFolder + "/Dedicated/Stage.unity", out var error), Is.True, error);
            _dedicatedPath = _tempFolder + "/Dedicated/Stage.unity";
            ActPreviewSceneService.SaveModifiedScenesConfirmation = null;
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject = null;
            ActPreviewSceneService.SaveModifiedScenesConfirmation = null;

            try
            {
                EditorBuildSettings.scenes = CopyBuildScenes(_originalBuildScenes);
            }
            catch (Exception)
            {
                // 下面尽量恢复。
            }

            // 切场景前把测试自己弄脏的临时场景存到临时路径（随后整目录删除），避免 TearDown 触发 Unity 保存确认模态。
            SaveDirtyTestSceneBeforeSwitching();

            try
            {
                // 退出临时场景回到开工前的活动场景（基线为未命名空场景时重建默认空场景：Main Camera + Directional Light）。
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
                // 下面统一核对。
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
                File.WriteAllText(ActEditorSettings.SettingsAssetPath, _savedSettingsText);
                AssetDatabase.ImportAsset(ActEditorSettings.SettingsAssetPath, ImportAssetOptions.ForceUpdate);
                ActEditorSettings.ClearCache();
                ActEditorSettings.Load(true);
            }
            catch (Exception)
            {
                // 下面统一断言。
            }

            Assert.That(File.ReadAllText(ActEditorSettings.SettingsAssetPath), Is.EqualTo(_savedSettingsText),
                "TearDown 必须把 ActEditorSettings.asset 原样恢复");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_originalActiveScenePath),
                "TearDown 必须还原开工前的活动场景");
            Assert.That(EditorBuildSettings.scenes.Length, Is.EqualTo(_originalBuildScenes.Length),
                "TearDown 必须还原 Build 场景列表");
            Assert.That(AssetDatabase.IsValidFolder(_tempFolder), Is.False, "TearDown 必须清理临时场景/资产目录");
        }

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

        // ------------------------------------------------------------------ 路径资产层校验

        [Test]
        public void ValidateScenePath_AcceptsMissingOrExistingScene_RejectsFoldersUnimportedFilesAndInvalidText()
        {
            var settingsBefore = _settings.ActPreviewSceneAssetPath;
            var activeBefore = SceneManager.GetActiveScene().handle;
            var missing = _tempFolder + "/Missing/Deep/Stage.unity";

            Assert.That(ActPreviewSceneService.TryValidateScenePath(missing, out var normalized, out var error), Is.True, error);
            Assert.That(normalized, Is.EqualTo(missing));
            Assert.That(error, Is.Null.Or.Empty);
            Assert.That(Directory.Exists(ToProjectPath(_tempFolder + "/Missing")), Is.False, "校验合法但缺失的路径不得创建目录");

            var existing = _tempFolder + "/Existing/Stage.unity";
            CreateSavedSceneAsset(existing, "Marker");
            Assert.That(ActPreviewSceneService.TryValidateScenePath(existing, out normalized, out error), Is.True, error);
            Assert.That(normalized, Is.EqualTo(existing));
            Assert.That(ActPreviewSceneService.IsSceneAssetAtPath(existing), Is.True);

            var folderAtScenePath = _tempFolder + "/Blocked/Stage.unity";
            AssetDatabase.CreateFolder(_tempFolder, "Blocked");
            AssetDatabase.CreateFolder(_tempFolder + "/Blocked", "Stage.unity");
            Assert.That(ActPreviewSceneService.TryValidateScenePath(folderAtScenePath, out normalized, out error), Is.False,
                "同名文件夹占据路径时不得作为场景资产");
            Assert.That(normalized, Is.Null);
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(error, Does.Contain("文件夹").Or.Contain("不是"), "原因应说明该路径不是可用场景资产：" + error);
            Assert.That(AssetDatabase.IsValidFolder(folderAtScenePath), Is.True, "校验不得删除已有文件夹");

            var unimported = _tempFolder + "/NotImported.unity";
            File.WriteAllText(ToProjectPath(unimported), "raw content");
            Assert.That(ActPreviewSceneService.TryValidateScenePath(unimported, out normalized, out error), Is.False,
                "已有磁盘文件但还不是场景资产时必须拒绝");
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(File.ReadAllText(ToProjectPath(unimported)), Is.EqualTo("raw content"), "校验不得覆盖已存在文件");
            File.Delete(ToProjectPath(unimported));

            Assert.That(ActPreviewSceneService.TryValidateScenePath("Assets/Res/Stage.txt", out normalized, out error), Is.False);
            Assert.That(error, Is.Not.Null.And.Not.Empty);

            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(settingsBefore), "校验不得修改生效设置");
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(activeBefore), "校验不得切换活动场景");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
        }

        [Test]
        public void Enter_WhenMissing_CreatesEmptyStageOnce_WithOnlyEnabledPerspectiveMainCameraAndDirectionalLight()
        {
            var target = _tempFolder + "/NewStage/Nested/Stage.unity";
            Assert.That(_settings.TrySetActPreviewScenePath(target, out var setError), Is.True, setError);
            _dedicatedPath = target;
            var buildScenesBefore = CopyBuildScenes(EditorBuildSettings.scenes);
            var seamCalls = 0;
            Func<bool> seam = () => { seamCalls++; return true; };

            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out var result, out var error, seam), Is.True, error);
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Kind, Is.EqualTo(ActPreviewSceneEntryKind.Created));
            Assert.That(result.ScenePath, Is.EqualTo(target));
            Assert.That(result.Created, Is.True);
            Assert.That(seamCalls, Is.EqualTo(1), "缺失场景在创建前必须经过保存确认接缝");
            Assert.That(error, Is.Null.Or.Empty);

            // 目录补建 + 场景保存并刷新导入。
            Assert.That(Directory.Exists(ToProjectPath(_tempFolder + "/NewStage/Nested")), Is.True, "缺失目录应在首次创建时补建");
            Assert.That(File.Exists(ToProjectPath(target)), Is.True, "应保存为普通 .unity 场景资产");
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(target), Is.Not.Null, "保存后应刷新导入为场景资产");

            var scene = SceneManager.GetActiveScene();
            Assert.That(scene.IsValid(), Is.True);
            Assert.That(scene.path, Is.EqualTo(target), "创建后应激活该专用场景");
            Assert.That(scene.handle, Is.EqualTo(result.Scene.handle));
            Assert.That(scene.isLoaded, Is.True);
            Assert.That(scene.isDirty, Is.False);
            Assert.That(scene.isSubScene, Is.False);
            Assert.That(EditorSceneManager.IsPreviewScene(scene), Is.False, "必须是普通可保存场景，不是 Preview Scene");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1), "Single 打开后只加载该场景");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.True);
            Assert.That(ActPreviewSceneService.IsDedicatedScene(scene), Is.True);

            // 仅必需对象：一个启用的透视 MainCamera（带当前管线相机数据）+ 一个启用的方向光。
            var roots = scene.GetRootGameObjects();
            Assert.That(roots.Length, Is.EqualTo(2), "空舞台只能有两个根对象（相机、方向光）");
            var cameras = new List<Camera>();
            var lights = new List<Light>();
            for (var i = 0; i < roots.Length; i++)
            {
                var root = roots[i];
                Assert.That(root.transform.childCount, Is.EqualTo(0), "空舞台不应有子对象：" + root.name);
                cameras.AddRange(root.GetComponents<Camera>());
                lights.AddRange(root.GetComponents<Light>());
                Assert.That(root.GetComponentsInChildren<Renderer>(true).Length, Is.EqualTo(0), "不应有网格/角色/地面/特效：" + root.name);
                Assert.That(root.GetComponentsInChildren<AudioListener>(true).Length, Is.EqualTo(0), "不应带监听器等额外组件：" + root.name);
                Assert.That(root.GetComponentsInChildren<Canvas>(true).Length, Is.EqualTo(0), "不应有预览事件 UI/Canvas：" + root.name);
                Assert.That(root.GetComponentsInChildren<ActRunner>(true).Length, Is.EqualTo(0), "不应有 Act 专用运行时逻辑：" + root.name);
                Assert.That(root.GetComponentsInChildren<Collider>(true).Length, Is.EqualTo(0), "不应有角色/地面碰撞体：" + root.name);
            }

            Assert.That(cameras.Count, Is.EqualTo(1), "应只有一个相机");
            Assert.That(lights.Count, Is.EqualTo(1), "应只有一个方向光");
            var camera = cameras[0];
            var light = lights[0];
            Assert.That(camera.enabled, Is.True);
            Assert.That(camera.orthographic, Is.False, "相机必须是透视相机");
            Assert.That(camera.CompareTag("MainCamera"), Is.True, "相机应作为 MainCamera");
            Assert.That(Camera.main, Is.SameAs(camera), "Camera.main 应解析到新场景的相机");
            Assert.That(camera.cameraType, Is.EqualTo(CameraType.Game));
            Assert.That(camera.targetTexture, Is.Null);
            Assert.That(light.enabled, Is.True);
            Assert.That(light.type, Is.EqualTo(LightType.Directional), "灯光必须是方向光");

            var urpDataType = ResolveUrpCameraDataTypeIfActivePipeline();
            if (urpDataType != null)
            {
                var cameraData = camera.GetComponent(urpDataType);
                Assert.That(cameraData, Is.Not.Null, "URP 下相机必须带 UniversalAdditionalCameraData 才能正常渲染");
                var renderTypeProperty = urpDataType.GetProperty("renderType", BindingFlags.Instance | BindingFlags.Public);
                Assert.That(renderTypeProperty, Is.Not.Null);
                Assert.That(renderTypeProperty.GetValue(cameraData, null).ToString(), Is.EqualTo("Base"), "相机应是 Base 相机");
            }

            // 不写入启用的 Build 场景列表。
            Assert.That(EditorBuildSettings.scenes.Length, Is.EqualTo(buildScenesBefore.Length), "创建不得改动 Build 场景列表");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneInEnabledBuildList(), Is.False);
            Assert.That(ActPreviewSceneService.GetDedicatedSceneBuildListWarning(), Is.Null);
            Assert.That(Array.FindIndex(EditorBuildSettings.scenes, s => s.path == target), Is.EqualTo(-1));

            // 再次点进入：已经加载，只激活、不重建、不重开场景、不重复创建对象、不再弹保存确认。
            var rootIds = new List<int>();
            for (var i = 0; i < roots.Length; i++)
            {
                rootIds.Add(roots[i].GetInstanceID());
            }

            var bytes = File.ReadAllBytes(ToProjectPath(target));
            var writeTime = File.GetLastWriteTimeUtc(ToProjectPath(target));
            seam = () => { seamCalls++; return false; };
            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out var again, out error, seam), Is.True, error);
            Assert.That(again.Kind, Is.EqualTo(ActPreviewSceneEntryKind.Activated));
            Assert.That(seamCalls, Is.EqualTo(1), "已加载场景只切活动场景，不应再弹保存确认");
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(scene.handle));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            var rootsAgain = SceneManager.GetActiveScene().GetRootGameObjects();
            Assert.That(rootsAgain.Length, Is.EqualTo(2), "再次进入不得重复创建相机/灯光");
            for (var i = 0; i < rootsAgain.Length; i++)
            {
                Assert.That(rootIds, Does.Contain(rootsAgain[i].GetInstanceID()), "再次进入不得重建/替换已有场景对象");
            }

            Assert.That(File.ReadAllBytes(ToProjectPath(target)), Is.EqualTo(bytes), "已加载时不得重写场景文件");
            Assert.That(File.GetLastWriteTimeUtc(ToProjectPath(target)), Is.EqualTo(writeTime));
        }

        [Test]
        public void CreatedStageCamera_RendersThroughActivePipeline()
        {
            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out var result, out var error, () => true), Is.True, error);
            Assert.That(result.Kind, Is.EqualTo(ActPreviewSceneEntryKind.Created));
            var camera = Camera.main;
            Assert.That(camera, Is.Not.Null, "新场景应有 MainCamera 相机");

            var oldFlags = camera.clearFlags;
            var oldBackground = camera.backgroundColor;
            var rt = new RenderTexture(64, 32, 24, RenderTextureFormat.ARGB32);
            Texture2D readback = null;
            try
            {
                rt.Create();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.25f, 0.5f, 0.75f, 1f);
                camera.targetTexture = rt;
                camera.Render();
                camera.targetTexture = null;

                var previous = RenderTexture.active;
                RenderTexture.active = rt;
                readback = new Texture2D(64, 32, TextureFormat.RGBA32, false);
                readback.ReadPixels(new Rect(0, 0, 64, 32), 0, 0);
                readback.Apply();
                RenderTexture.active = previous;

                var pixel = readback.GetPixel(32, 16);
                Assert.That(pixel.r, Is.EqualTo(0.25f).Within(0.03f), "URP 渲染结果应写入清屏颜色（R）");
                Assert.That(pixel.g, Is.EqualTo(0.50f).Within(0.03f), "URP 渲染结果应写入清屏颜色（G）");
                Assert.That(pixel.b, Is.EqualTo(0.75f).Within(0.03f), "URP 渲染结果应写入清屏颜色（B）");
                Assert.That(pixel.a, Is.EqualTo(1f).Within(0.03f));
            }
            finally
            {
                camera.targetTexture = null;
                camera.clearFlags = oldFlags;
                camera.backgroundColor = oldBackground;
                if (readback != null)
                {
                    UnityEngine.Object.DestroyImmediate(readback);
                }

                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        [Test]
        public void Enter_ExistingNotLoadedScene_OpensWithSingleAndActivates_WithoutRewriting()
        {
            var target = _tempFolder + "/Existing/Stage.unity";
            CreateSavedSceneAsset(target, "ExistingMarker", "ExistingSecond");
            Assert.That(_settings.TrySetActPreviewScenePath(target, out var setError), Is.True, setError);
            var bytes = File.ReadAllBytes(ToProjectPath(target));
            var seamCalls = 0;

            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out var result, out var error, () => { seamCalls++; return true; }), Is.True, error);
            Assert.That(result.Kind, Is.EqualTo(ActPreviewSceneEntryKind.Opened));
            Assert.That(result.ScenePath, Is.EqualTo(target));
            Assert.That(seamCalls, Is.EqualTo(1), "未加载场景 Single 打开前必须经过保存确认");
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(target), "应以 Single 打开并激活该场景");
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(result.Scene.handle));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1), "Single 打开后原工作场景应卸载");
            Assert.That(SceneManager.GetSceneByPath(_workScenePath).IsValid(), Is.False, "Single 打开后不应继续加载工作场景");
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.False);
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.True);

            var rootNames = new List<string>();
            var roots = SceneManager.GetActiveScene().GetRootGameObjects();
            for (var i = 0; i < roots.Length; i++)
            {
                rootNames.Add(roots[i].name);
            }

            Assert.That(rootNames, Is.EquivalentTo(new[] { "ExistingMarker", "ExistingSecond" }), "已有场景应原样打开，不追加空舞台相机/灯光");
            Assert.That(File.ReadAllBytes(ToProjectPath(target)), Is.EqualTo(bytes), "打开已有场景不得重写其内容");
        }

        [Test]
        public void Enter_ExistingLoadedScene_OnlyActivates_PreservesObjects_AndDoesNotPrompt()
        {
            var target = _tempFolder + "/Loaded/Stage.unity";
            CreateSavedSceneAsset(target, "LoadedMarker");
            Assert.That(_settings.TrySetActPreviewScenePath(target, out var setError), Is.True, setError);

            var workScene = SceneManager.GetSceneByPath(_workScenePath);
            Assert.That(workScene.IsValid(), Is.True);
            var loaded = EditorSceneManager.OpenScene(target, OpenSceneMode.Additive);
            Assert.That(loaded.IsValid() && loaded.isLoaded, Is.True, "夹具：临时专用场景应以 Additive 加载");
            if (SceneManager.GetActiveScene().handle != workScene.handle)
            {
                EditorSceneManager.SetActiveScene(workScene);
            }

            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(workScene.handle), "夹具：当前活动场景应为工作场景");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(2));

            var loadedHandle = loaded.handle;
            var roots = loaded.GetRootGameObjects();
            Assert.That(roots.Length, Is.EqualTo(1));
            var markerId = roots[0].GetInstanceID();
            var bytes = File.ReadAllBytes(ToProjectPath(target));
            var seamCalls = 0;
            Func<bool> seam = () => { seamCalls++; return false; };

            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out var result, out var error, seam), Is.True, error);
            Assert.That(result.Kind, Is.EqualTo(ActPreviewSceneEntryKind.Activated), "已加载场景只需设为活动场景");
            Assert.That(seamCalls, Is.EqualTo(0), "已加载场景只切活动场景，不应走保存确认");
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(loadedHandle));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(2), "不重开、不卸载其他已加载场景");
            Assert.That(SceneManager.GetSceneByPath(target).handle, Is.EqualTo(loadedHandle), "场景句柄不得变化（未重开）");
            Assert.That(SceneManager.GetSceneByPath(_workScenePath).IsValid(), Is.True, "原活动工作场景应仍保持加载");

            var rootsAfter = SceneManager.GetActiveScene().GetRootGameObjects();
            Assert.That(rootsAfter.Length, Is.EqualTo(1), "不得重新打开导致对象重建，也不得追加空舞台对象");
            Assert.That(rootsAfter[0].GetInstanceID(), Is.EqualTo(markerId), "已加载场景里的对象实例应保持同一个");
            Assert.That(File.ReadAllBytes(ToProjectPath(target)), Is.EqualTo(bytes), "已加载时不得改写场景文件");

            // 已经是活动场景时再点进入：仍是已加载激活，不重开、不丢对象。
            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out var again, out error, seam), Is.True, error);
            Assert.That(again.Kind, Is.EqualTo(ActPreviewSceneEntryKind.Activated));
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(loadedHandle));
            Assert.That(SceneManager.GetActiveScene().GetRootGameObjects()[0].GetInstanceID(), Is.EqualTo(markerId));
            Assert.That(seamCalls, Is.EqualTo(0));
        }

        [Test]
        public void Enter_WhenSaveConfirmationCancelled_LeavesCurrentSceneUntouched_AndDoesNotCreateOrOpen()
        {
            // 缺失场景：取消后不创建、不切场景、未保存改动与脏标记原样保留。
            var missingTarget = _tempFolder + "/CancelNew/Stage.unity";
            Assert.That(_settings.TrySetActPreviewScenePath(missingTarget, out var setError), Is.True, setError);
            var workScene = SceneManager.GetSceneByPath(_workScenePath);
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(workScene.handle), "夹具：活动场景应是临时工作场景");
            EditorSceneManager.MarkSceneDirty(workScene);
            Assert.That(workScene.isDirty, Is.True, "夹具：当前工作场景有未保存修改");
            var activeHandle = workScene.handle;
            var seamCalls = 0;

            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out var result, out var error, () => { seamCalls++; return false; }), Is.False,
                "用户取消保存提示时不得进入专用场景");
            Assert.That(seamCalls, Is.EqualTo(1));
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(error, Does.Contain("取消"), "原因应说明已取消进入：" + error);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(activeHandle), "取消后当前场景应保持原样");
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.True, "取消后未保存修改/脏标记应保持原样");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            Assert.That(File.Exists(ToProjectPath(missingTarget)), Is.False, "取消后不得创建场景资产");
            Assert.That(Directory.Exists(ToProjectPath(_tempFolder + "/CancelNew")), Is.False, "取消后不得补建目录");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.False);

            // 已有但未加载场景：取消后同样不打开、不切换、不丢未保存修改。
            var existingTarget = _tempFolder + "/CancelOpen/Stage.unity";
            CreateSavedSceneAsset(existingTarget, "ExistingMarker");
            Assert.That(_settings.TrySetActPreviewScenePath(existingTarget, out setError), Is.True, setError);
            var existingBytes = File.ReadAllBytes(ToProjectPath(existingTarget));

            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out result, out error, () => { seamCalls++; return false; }), Is.False);
            Assert.That(seamCalls, Is.EqualTo(2));
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(activeHandle));
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.True);
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            Assert.That(SceneManager.GetSceneByPath(existingTarget).IsValid(), Is.False, "取消后不得打开未加载的专用场景");
            Assert.That(File.ReadAllBytes(ToProjectPath(existingTarget)), Is.EqualTo(existingBytes));
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.False);

            // 之后用户选择继续（保存/不保存由 Unity 标准对话框处理）：重试成功进入并创建/打开。
            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out result, out error, () => true), Is.True, error);
            Assert.That(result.Kind, Is.EqualTo(ActPreviewSceneEntryKind.Opened));
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(existingTarget));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
        }

        [Test]
        public void Enter_NonSceneAssetAtConfiguredPath_IsRejected_WithoutOverwritingOrSwitching()
        {
            var blockedFolder = _tempFolder + "/Blocked/Stage.unity";
            AssetDatabase.CreateFolder(_tempFolder, "Blocked");
            AssetDatabase.CreateFolder(_tempFolder + "/Blocked", "Stage.unity");
            var seamCalls = 0;
            Func<bool> seam = () => { seamCalls++; return true; };
            var workHandle = SceneManager.GetActiveScene().handle;

            ForceScenePathField(blockedFolder);
            Assert.That(_settings.ActPreviewSceneAssetPath, Is.EqualTo(blockedFolder), "夹具：强制生效路径指向同名文件夹");
            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out var result, out var error, seam), Is.False,
                "已存在同名文件夹时不得作为场景打开或覆盖");
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(seamCalls, Is.EqualTo(0), "路径不是可用场景资产时不应进入保存确认");
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(workHandle));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            Assert.That(AssetDatabase.IsValidFolder(blockedFolder), Is.True, "不得覆盖/删除已存在文件夹");
            Assert.That(Directory.GetFileSystemEntries(ToProjectPath(blockedFolder)).Length, Is.EqualTo(0));

            var rawFile = _tempFolder + "/RawStage.unity";
            File.WriteAllText(ToProjectPath(rawFile), "raw content that is not a scene asset");
            ForceScenePathField(rawFile);
            Assert.That(ActPreviewSceneService.TryEnterDedicatedScene(_settings, out result, out error, seam), Is.False,
                "已存在但不是场景资产的路径不得被使用或覆盖");
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(seamCalls, Is.EqualTo(0));
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(workHandle));
            Assert.That(File.ReadAllText(ToProjectPath(rawFile)), Is.EqualTo("raw content that is not a scene asset"), "拒绝时不得覆盖已存在文件");
            File.Delete(ToProjectPath(rawFile));
        }

        // ------------------------------------------------------------------ Build 列表只读提示

        [Test]
        public void BuildListWarning_ReflectsEnabledEntries_WithoutChangingBuildSettings()
        {
            Assert.That(ActPreviewSceneService.IsDedicatedSceneInEnabledBuildList(), Is.False);
            Assert.That(ActPreviewSceneService.GetDedicatedSceneBuildListWarning(), Is.Null);

            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            list.Add(new EditorBuildSettingsScene(_dedicatedPath, true));
            EditorBuildSettings.scenes = list.ToArray();
            try
            {
                Assert.That(ActPreviewSceneService.IsSceneInEnabledBuildList(_dedicatedPath), Is.True);
                Assert.That(ActPreviewSceneService.IsDedicatedSceneInEnabledBuildList(), Is.True);
                var warning = ActPreviewSceneService.GetDedicatedSceneBuildListWarning();
                Assert.That(warning, Is.Not.Null.And.Not.Empty, "加入启用 Build 列表后窗口应能读到可见提示");
                Assert.That(warning, Does.Contain(_dedicatedPath), "提示应指明哪个场景在启用 Build 列表里");
                Assert.That(warning, Does.Contain("Build").Or.Contain("构建"), "提示应说明构建风险：" + warning);
                Assert.That(warning, Does.Contain("不会自动"), "提示应说明工具不会擅自改构建设置：" + warning);

                // 工具只读提示：没有擅自移除该启用条目。
                Assert.That(EditorBuildSettings.scenes.Length, Is.EqualTo(list.Count), "工具不得擅自改动构建设置");
                var entry = Array.Find(EditorBuildSettings.scenes, s => s.path == _dedicatedPath);
                Assert.That(entry, Is.Not.Null);
                Assert.That(entry.enabled, Is.True, "工具不得擅自禁用/移除被加入的专用场景");

                // 仅在禁用条目里（enabled=false）不算已加入启用列表。
                list[list.Count - 1] = new EditorBuildSettingsScene(_dedicatedPath, false);
                EditorBuildSettings.scenes = list.ToArray();
                Assert.That(ActPreviewSceneService.IsDedicatedSceneInEnabledBuildList(), Is.False);
                Assert.That(ActPreviewSceneService.GetDedicatedSceneBuildListWarning(), Is.Null);

                // 生效路径换到别处时，旧路径在列表里不产生提示。
                list[list.Count - 1] = new EditorBuildSettingsScene(_dedicatedPath, true);
                EditorBuildSettings.scenes = list.ToArray();
                Assert.That(_settings.TrySetActPreviewScenePath(_tempFolder + "/Other/Stage.unity", out var setError), Is.True, setError);
                Assert.That(ActPreviewSceneService.IsDedicatedSceneInEnabledBuildList(), Is.False);
                Assert.That(ActPreviewSceneService.GetDedicatedSceneBuildListWarning(), Is.Null);

                // 恢复原列表后提示消失。
                EditorBuildSettings.scenes = CopyBuildScenes(_originalBuildScenes);
                Assert.That(ActPreviewSceneService.IsDedicatedSceneInEnabledBuildList(), Is.False);
                Assert.That(ActPreviewSceneService.GetDedicatedSceneBuildListWarning(), Is.Null);
            }
            finally
            {
                EditorBuildSettings.scenes = CopyBuildScenes(_originalBuildScenes);
            }
        }

        // ------------------------------------------------------------------ 07+ 查询 API：专用场景加载/活动

        [Test]
        public void DedicatedSceneQueries_ReflectLoadedAndActiveState_AndStopRecognizingOldPath()
        {
            var target = _tempFolder + "/Queries/Stage.unity";
            Assert.That(_settings.TrySetActPreviewScenePath(target, out var setError), Is.True, setError);
            var workScene = SceneManager.GetSceneByPath(_workScenePath);
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(target), Is.True);
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(_workScenePath), Is.False);
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(DefaultPath), Is.False);
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.False);
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.False);
            Assert.That(ActPreviewSceneService.TryGetDedicatedScene(out var scene), Is.False);
            Assert.That(ActPreviewSceneService.TryGetActiveDedicatedScene(out scene), Is.False);

            // 已加载但不是活动场景。
            CreateSavedSceneAsset(target, "DedicatedMarker");
            var loaded = EditorSceneManager.OpenScene(target, OpenSceneMode.Additive);
            if (SceneManager.GetActiveScene().handle != workScene.handle)
            {
                EditorSceneManager.SetActiveScene(workScene);
            }

            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(workScene.handle));
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.True, "已加载（即使非活动）应被识别为专用场景");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.False, "非活动时不得视为已激活的专用场景");
            Assert.That(ActPreviewSceneService.TryGetDedicatedScene(out scene), Is.True);
            Assert.That(scene.handle, Is.EqualTo(loaded.handle));
            Assert.That(ActPreviewSceneService.IsDedicatedScene(scene), Is.True);
            Assert.That(ActPreviewSceneService.IsDedicatedScene(workScene), Is.False, "工作场景不是专用场景");
            Assert.That(ActPreviewSceneService.TryGetActiveDedicatedScene(out scene), Is.False);

            // 设为活动场景后：已加载且活动。
            Assert.That(EditorSceneManager.SetActiveScene(loaded), Is.True, "夹具：应能切换到已加载的专用场景");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.True);
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.True);
            Assert.That(ActPreviewSceneService.TryGetActiveDedicatedScene(out scene), Is.True);
            Assert.That(scene.handle, Is.EqualTo(loaded.handle));

            // 改路径后旧场景留在原处但不再被认作专用场景，新路径尚未加载。
            var newTarget = _tempFolder + "/Queries2/Stage.unity";
            Assert.That(_settings.TrySetActPreviewScenePath(newTarget, out setError), Is.True, setError);
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(target), Is.False, "旧路径不再被认作专用场景");
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(newTarget), Is.True);
            Assert.That(ActPreviewSceneService.IsDedicatedScene(loaded), Is.False, "旧路径的已加载场景不再是专用场景");
            Assert.That(ActPreviewSceneService.IsDedicatedSceneLoaded, Is.False);
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.False);
            Assert.That(ActPreviewSceneService.TryGetDedicatedScene(out scene), Is.False);
            Assert.That(ActPreviewSceneService.TryGetActiveDedicatedScene(out scene), Is.False);
            Assert.That(File.Exists(ToProjectPath(target)), Is.True, "改路径不得删除旧场景文件");
        }

        // ------------------------------------------------------------------ fixture helpers

        private void ForceScenePathField(string path)
        {
            var serialized = new SerializedObject(_settings);
            var field = serialized.FindProperty("actPreviewScenePath");
            Assert.That(field, Is.Not.Null, "找不到 actPreviewScenePath 序列化字段");
            field.stringValue = path;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void CloseOpenActEditorWindows()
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
            var pipeline = GraphicsSettings.currentRenderPipeline;
            if (pipeline == null || pipeline.GetType().FullName.IndexOf("Universal", StringComparison.Ordinal) < 0)
            {
                return null;
            }

            var type = Type.GetType(UrpCameraDataTypeName + ", " + UrpRuntimeAssemblyName, false);
            if (type != null)
            {
                return type;
            }

            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (var i = 0; i < assemblies.Length; i++)
            {
                type = assemblies[i].GetType(UrpCameraDataTypeName, false);
                if (type != null)
                {
                    return type;
                }
            }

            return null;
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
