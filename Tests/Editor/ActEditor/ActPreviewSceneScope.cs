using System;
using System.IO;
using NUnit.Framework;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Ticket 07 直接预览测试的临时场景夹具：创建已保存的临时工作场景与专用 ACT 场景（含测试目标）、
    /// 把项目设置路径指向临时专用场景，并在收尾还原活动场景、设置资产与临时资产。
    /// 模式沿用 06 的 SceneService 测试（SaveScene 后不对仍打开的场景做 ForceUpdate，避免原生「外部修改」模态）。
    /// </summary>
    internal sealed class ActPreviewSceneScope
    {
        public string TempFolder { get; private set; }
        public string WorkScenePath { get; private set; }
        public string DedicatedScenePath { get; private set; }
        public string SavedSettingsText { get; private set; }
        public string OriginalActiveScenePath { get; private set; }
        public bool HadUntitledBaseline { get; private set; }
        public int OriginalPreviewSceneCount { get; private set; }
        public Scene WorkScene { get; private set; }
        public GameObject WorkTarget { get; private set; }
        public GameObject WorkMarker { get; private set; }

        private bool _ended;

        public static ActPreviewSceneScope Begin(string folderPrefix)
        {
            var scope = new ActPreviewSceneScope();
            scope.SavedSettingsText = File.ReadAllText(ActEditorSettings.SettingsAssetPath);
            ActEditorSettings.ClearCache();
            ActEditorSettings.Load(true);

            var active = SceneManager.GetActiveScene();
            scope.OriginalActiveScenePath = active.path;
            scope.HadUntitledBaseline = string.IsNullOrEmpty(scope.OriginalActiveScenePath);
            scope.OriginalPreviewSceneCount = EditorSceneManager.previewSceneCount;
            scope.TempFolder = "Assets/" + folderPrefix + "_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(scope.TempFolder));
            return scope;
        }

        /// <summary>新建已保存、干净的临时工作场景（Single 激活），带 WorkMarker 与 WorkTarget（仅普通 GameObject）。</summary>
        public Scene CreateWorkScene()
        {
            WorkScenePath = TempFolder + "/Work.unity";
            var work = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            WorkScene = work;
            WorkMarker = new GameObject("WorkMarker");
            WorkTarget = new GameObject("OtherSceneTarget");
            Assert.That(EditorSceneManager.SaveScene(work, WorkScenePath), Is.True, "夹具：无法保存临时工作场景");
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(WorkScenePath), Is.Not.Null,
                "夹具：SaveScene 后临时工作场景应已登记进 AssetDatabase");
            return work;
        }

        /// <summary>新建空的临时专用场景（Single 激活；尚未保存）。调用方添加对象后调用 <see cref="SaveDedicatedScene"/>。</summary>
        public Scene CreateDedicatedScene()
        {
            DedicatedScenePath = TempFolder + "/Dedicated/Stage.unity";
            return EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        /// <summary>保存临时专用场景资产、登记路径配置并保持它为活动场景（不卸载已加载的其它场景）。</summary>
        public void SaveDedicatedScene(Scene scene)
        {
            EnsureAssetFolder(DedicatedScenePath.Substring(0, DedicatedScenePath.LastIndexOf('/')));
            Assert.That(EditorSceneManager.SaveScene(scene, DedicatedScenePath), Is.True, "夹具：无法保存临时专用场景");
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(DedicatedScenePath), Is.Not.Null,
                "夹具：SaveScene 后临时专用场景应已登记为场景资产");
            Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(DedicatedScenePath, out var error), Is.True, error);
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.True, "夹具：专用场景应已加载并激活");
        }

        /// <summary>把临时工作场景以 Additive 重新加载，并保持专用场景为活动场景（用于「其他已加载场景对象」用例）。</summary>
        public Scene OpenWorkAdditive()
        {
            var work = EditorSceneManager.OpenScene(WorkScenePath, OpenSceneMode.Additive);
            var dedicated = SceneManager.GetSceneByPath(DedicatedScenePath);
            if (dedicated.IsValid() && dedicated.isLoaded)
            {
                EditorSceneManager.SetActiveScene(dedicated);
            }

            // CreateDedicatedScene 的 Single 新场景会卸载工作场景，重新加载后需要按名字解析出新的对象引用。
            WorkScene = work;
            var roots = work.GetRootGameObjects();
            for (var i = 0; i < roots.Length; i++)
            {
                if (roots[i].name == "OtherSceneTarget")
                {
                    WorkTarget = roots[i];
                }
                else if (roots[i].name == "WorkMarker")
                {
                    WorkMarker = roots[i];
                }
            }

            Assert.That(WorkTarget, Is.Not.Null, "夹具：重新加载工作场景后应能解析 OtherSceneTarget");
            return work;
        }

        /// <summary>收尾：保存被测试弄脏的临时候选场景（随后整目录删除）、还原原活动场景、删临时资产、还原设置资产。</summary>
        public void End()
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            try
            {
                SaveDirtyTemporarySceneBeforeSwitching();
            }
            catch (Exception)
            {
                // 尽力而为；不掩盖测试真实断言。
            }

            try
            {
                if (!HadUntitledBaseline && File.Exists(OriginalActiveScenePath))
                {
                    EditorSceneManager.OpenScene(OriginalActiveScenePath, OpenSceneMode.Single);
                }
                else
                {
                    EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
                }
            }
            catch (Exception)
            {
                // 下面继续清理。
            }

            try
            {
                if (!string.IsNullOrEmpty(TempFolder) && AssetDatabase.IsValidFolder(TempFolder))
                {
                    AssetDatabase.DeleteAsset(TempFolder);
                }

                AssetDatabase.Refresh();
            }
            catch (Exception)
            {
                // 清理临时夹具。
            }

            try
            {
                File.WriteAllText(ActEditorSettings.SettingsAssetPath, SavedSettingsText);
                AssetDatabase.ImportAsset(ActEditorSettings.SettingsAssetPath, ImportAssetOptions.ForceUpdate);
                ActEditorSettings.ClearCache();
                ActEditorSettings.Load(true);
            }
            catch (Exception)
            {
                // 清理设置资产。
            }
        }

        private void SaveDirtyTemporarySceneBeforeSwitching()
        {
            var active = SceneManager.GetActiveScene();
            if (!active.IsValid() || !active.isLoaded || !active.isDirty)
            {
                return;
            }

            if (!string.IsNullOrEmpty(active.path) && active.path.StartsWith(TempFolder + "/", StringComparison.Ordinal))
            {
                EditorSceneManager.SaveScene(active);
            }
            else if (string.IsNullOrEmpty(active.path) && !string.IsNullOrEmpty(WorkScenePath))
            {
                EditorSceneManager.SaveScene(active, WorkScenePath);
            }
        }

        public static void EnsureAssetFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            var parent = folder.Substring(0, folder.LastIndexOf('/'));
            var name = folder.Substring(folder.LastIndexOf('/') + 1);
            EnsureAssetFolder(parent);
            AssetDatabase.CreateFolder(parent, name);
        }
    }
}
