using System;
using NUnit.Framework;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Ticket 10 跨 Play 域目标身份（<see cref="ActPreviewPlayIdentity"/>）EditMode 回归：真实已保存场景对象/场景内 Prefab 实例的
    /// GlobalObjectId 捕获→解析 round-trip 命中同一对象；未保存未命名场景对象（全零 GID）与 Project Prefab 资产不可捕获；
    /// 删除/同名新建替换/错误专用场景路径/坏串/全零串一律解析失败（绝不按名字/层级兜底）；handoff 键读写清空。
    /// </summary>
    [TestFixture]
    public class ActPreviewPlayIdentityTests
    {
        private ActPreviewSceneScope _scope;
        private Scene _dedicated;
        private GameObject _target;
        private string _savedEntryGid;
        private string _savedEntryScene;
        private string _savedReturnGid;
        private string _savedReturnScene;

        [SetUp]
        public void SetUp()
        {
            _savedEntryGid = SessionState.GetString(ActPreviewPlayIdentity.EntryTargetGidKey, string.Empty);
            _savedEntryScene = SessionState.GetString(ActPreviewPlayIdentity.EntryScenePathKey, string.Empty);
            _savedReturnGid = SessionState.GetString(ActPreviewPlayIdentity.ReturnTargetGidKey, string.Empty);
            _savedReturnScene = SessionState.GetString(ActPreviewPlayIdentity.ReturnScenePathKey, string.Empty);
            ActPreviewPlayIdentity.ClearHandoff();

            _scope = ActPreviewSceneScope.Begin("__Act10IdentityTests_");
            _scope.CreateWorkScene();
            _dedicated = _scope.CreateDedicatedScene();
            _target = new GameObject("IdentityTarget");
            SceneManager.MoveGameObjectToScene(_target, _dedicated);
            _target.transform.localPosition = new Vector3(2f, 3f, 4f);
            _scope.SaveDedicatedScene(_dedicated);
            _scope.OpenWorkAdditive();
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                _scope?.End();
                _scope = null;
            }
            catch (Exception)
            {
                // 清理临时场景/设置。
            }

            RestoreOrErase(ActPreviewPlayIdentity.EntryTargetGidKey, _savedEntryGid);
            RestoreOrErase(ActPreviewPlayIdentity.EntryScenePathKey, _savedEntryScene);
            RestoreOrErase(ActPreviewPlayIdentity.ReturnTargetGidKey, _savedReturnGid);
            RestoreOrErase(ActPreviewPlayIdentity.ReturnScenePathKey, _savedReturnScene);
            ActPreviewPlayIdentity.ClearHandoff();
        }

        private static void RestoreOrErase(string key, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                SessionState.EraseString(key);
            }
            else
            {
                SessionState.SetString(key, value);
            }
        }

        [Test]
        public void SavedSceneObject_CaptureResolve_RoundTripsToSameObject_AndWrongScenePathIsRejected()
        {
            Assert.That(ActPreviewPlayIdentity.TryCapture(_target, out var gid), Is.True, "已保存专用场景对象应能捕获有效 GID");
            Assert.That(gid, Is.Not.Null.And.Not.Empty);
            Assert.That(gid.StartsWith("GlobalObjectId_V1-2-", StringComparison.Ordinal), Is.True, "已保存场景对象应得到 type=2 的有效 GID：" + gid);

            Assert.That(ActPreviewPlayIdentity.TryResolve(gid, _scope.DedicatedScenePath, out var resolved, out var reason), Is.True, reason);
            Assert.That(resolved, Is.SameAs(_target), "round-trip 应解析到同一个对象");
            Assert.That(resolved.scene.path, Is.EqualTo(_scope.DedicatedScenePath));

            Assert.That(ActPreviewPlayIdentity.TryResolve(gid, _scope.WorkScenePath, out var wrongTarget, out var wrongReason), Is.False,
                "期望场景路径不是当前生效专用场景路径时必须拒绝");
            Assert.That(wrongTarget, Is.Null);
            Assert.That(wrongReason, Does.Contain("路径"));
        }

        [Test]
        public void ScenePrefabInstance_CaptureResolve_ResolvesToSceneInstance_NotAsset()
        {
            var source = new GameObject("IdentityPrefabSource");
            SceneManager.MoveGameObjectToScene(source, _dedicated);
            source.AddComponent<BoxCollider>();
            var prefabPath = _scope.TempFolder + "/IdentityPrefab.prefab";
            var prefabAsset = PrefabUtility.SaveAsPrefabAsset(source, prefabPath);
            Assert.That(prefabAsset, Is.Not.Null);
            UnityEngine.Object.DestroyImmediate(source);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefabAsset, _dedicated);
            instance.name = "IdentityPrefabInstance";
            instance.transform.localPosition = new Vector3(7f, 0f, 0f);
            Assert.That(EditorSceneManager.SaveScene(_dedicated), Is.True);

            var assetGo = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(assetGo, Is.Not.Null);
            Assert.That(ActPreviewPlayIdentity.TryCapture(assetGo, out _), Is.False, "Project Prefab 资产不可作为跨域目标身份捕获");

            Assert.That(ActPreviewPlayIdentity.TryCapture(instance, out var gid), Is.True, "场景内 Prefab 实例应能捕获 GID");
            Assert.That(ActPreviewPlayIdentity.TryResolve(gid, _scope.DedicatedScenePath, out var resolved, out var reason), Is.True, reason);
            Assert.That(resolved, Is.SameAs(instance), "应解析到场景实例而不是 Prefab 资产");
            Assert.That(resolved, Is.Not.SameAs(assetGo));
            Assert.That(EditorUtility.IsPersistent(resolved), Is.False);
            Assert.That(resolved.scene.path, Is.EqualTo(_scope.DedicatedScenePath));
            Assert.That(resolved.GetInstanceID(), Is.Not.EqualTo(assetGo.GetInstanceID()));
        }

        [Test]
        public void UntitledSceneObject_AndPersistentAsset_AreNotCapturable()
        {
            var prefabSource = new GameObject("IdentityAssetOnly");
            SceneManager.MoveGameObjectToScene(prefabSource, _dedicated);
            var prefabPath = _scope.TempFolder + "/IdentityAssetOnly.prefab";
            var prefabAsset = PrefabUtility.SaveAsPrefabAsset(prefabSource, prefabPath);
            UnityEngine.Object.DestroyImmediate(prefabSource);
            Assert.That(ActPreviewPlayIdentity.TryCapture(prefabAsset, out var assetGid), Is.False, "persistent Prefab 资产不可捕获");
            Assert.That(assetGid, Is.Null);

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var untitled = new GameObject("UntitledIdentityTarget");
            Assert.That(ActPreviewPlayIdentity.TryCapture(untitled, out var untitledGid), Is.False, "未保存/未命名场景对象的全零 GID 不可捕获");
            Assert.That(untitledGid, Is.Null);
        }

        [Test]
        public void DeletedObject_AndSameNameReplacement_DoNotResolveToOldIdentity()
        {
            Assert.That(ActPreviewPlayIdentity.TryCapture(_target, out var oldGid), Is.True);

            // 同名同位置的另一个实例（不同的 GID；例如原对象仍在时新建，或来自其它场景）。
            var replacement = new GameObject(_target.name);
            SceneManager.MoveGameObjectToScene(replacement, _dedicated);
            replacement.transform.localPosition = _target.transform.localPosition;
            Assert.That(ActPreviewPlayIdentity.TryCapture(replacement, out var replacementGid), Is.True);
            Assert.That(replacementGid, Is.Not.EqualTo(oldGid), "同时存在的同名新实例应有不同 GID");

            UnityEngine.Object.DestroyImmediate(_target);
            _target = null;
            Assert.That(EditorSceneManager.SaveScene(_dedicated), Is.True);

            Assert.That(ActPreviewPlayIdentity.TryResolve(oldGid, _scope.DedicatedScenePath, out var resolved, out var reason), Is.False,
                "删除原对象后同名同位置的新实例不得冒充旧身份");
            Assert.That(resolved, Is.Null);
            Assert.That(reason, Does.Contain("找不到").Or.Contain("不存在"));

            Assert.That(ActPreviewPlayIdentity.TryResolve(replacementGid, _scope.DedicatedScenePath, out var resolved2, out _), Is.True,
                "新实例自己的 GID 仍可解析到它本身（只是不冒充旧身份）");
            Assert.That(resolved2, Is.SameAs(replacement));

            // 其它场景里的同名对象也不是旧身份。
            var sameNameInWork = new GameObject("IdentityTarget");
            SceneManager.MoveGameObjectToScene(sameNameInWork, _scope.WorkScene);
            Assert.That(ActPreviewPlayIdentity.TryCapture(sameNameInWork, out var workGid), Is.True);
            Assert.That(ActPreviewPlayIdentity.TryResolve(workGid, _scope.DedicatedScenePath, out var wrongResolved, out var wrongReason), Is.False,
                "属于工作场景的同名对象不得作为专用场景目标身份");
            Assert.That(wrongResolved, Is.Null);
            Assert.That(wrongReason, Does.Contain("路径").Or.Contain("场景"));
        }

        [Test]
        public void InvalidOrAllZeroGid_AndChangedDedicatedPath_AreRejected()
        {
            Assert.That(ActPreviewPlayIdentity.TryResolve(null, _scope.DedicatedScenePath, out _, out _), Is.False);
            Assert.That(ActPreviewPlayIdentity.TryResolve(string.Empty, _scope.DedicatedScenePath, out _, out _), Is.False);
            Assert.That(ActPreviewPlayIdentity.TryResolve("not-a-gid", _scope.DedicatedScenePath, out _, out _), Is.False);
            Assert.That(ActPreviewPlayIdentity.TryResolve(new GlobalObjectId().ToString(), _scope.DedicatedScenePath, out _, out _), Is.False);
            Assert.That(ActPreviewPlayIdentity.TryResolve(new GlobalObjectId().ToString(), _scope.DedicatedScenePath, out _, out var zeroReason), Is.False);
            Assert.That(zeroReason, Is.Not.Null.And.Not.Empty);
            Assert.That(ActPreviewPlayIdentity.IsValid(new GlobalObjectId()), Is.False);
            Assert.That(ActPreviewPlayIdentity.IsValid(default(GlobalObjectId)), Is.False);

            Assert.That(ActPreviewPlayIdentity.TryCapture(_target, out var gid), Is.True);
            Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(_scope.WorkScenePath, out var error), Is.True, error);
            Assert.That(ActPreviewPlayIdentity.TryResolve(gid, _scope.DedicatedScenePath, out var resolved, out var reason), Is.False,
                "专用场景路径变更后旧身份不得保留");
            Assert.That(resolved, Is.Null);
            Assert.That(reason, Does.Contain("路径"));
        }

        [Test]
        public void HandoffKeys_WriteReadClear_RoundTripOnlyValidTargets()
        {
            Assert.That(ActPreviewPlayIdentity.TryReadEntryHandoff(out _, out _), Is.False);
            Assert.That(ActPreviewPlayIdentity.TryReadReturnHandoff(out _, out _), Is.False);

            Assert.That(ActPreviewPlayIdentity.TryWriteEntryHandoff(_target), Is.True);
            Assert.That(ActPreviewPlayIdentity.TryReadEntryHandoff(out var gid, out var scenePath), Is.True);
            Assert.That(scenePath, Is.EqualTo(_scope.DedicatedScenePath));
            Assert.That(ActPreviewPlayIdentity.TryResolve(gid, scenePath, out var resolved, out _), Is.True);
            Assert.That(resolved, Is.SameAs(_target));
            Assert.That(SessionState.GetString(ActPreviewPlayIdentity.EntryTargetGidKey, string.Empty), Is.EqualTo(gid));

            ActPreviewPlayIdentity.ClearEntryHandoff();
            Assert.That(ActPreviewPlayIdentity.TryReadEntryHandoff(out _, out _), Is.False);

            Assert.That(ActPreviewPlayIdentity.TryWriteReturnHandoff(_target), Is.True);
            Assert.That(ActPreviewPlayIdentity.TryReadReturnHandoff(out var returnGid, out var returnPath), Is.True);
            Assert.That(returnPath, Is.EqualTo(_scope.DedicatedScenePath));
            Assert.That(returnGid, Is.EqualTo(gid));

            ActPreviewPlayIdentity.ClearHandoff();
            Assert.That(ActPreviewPlayIdentity.TryReadEntryHandoff(out _, out _), Is.False);
            Assert.That(ActPreviewPlayIdentity.TryReadReturnHandoff(out _, out _), Is.False);

            // 无效目标（null）写入会清掉旧 handoff。
            Assert.That(ActPreviewPlayIdentity.TryWriteEntryHandoff(_target), Is.True);
            Assert.That(ActPreviewPlayIdentity.TryWriteEntryHandoff(null), Is.False);
            Assert.That(ActPreviewPlayIdentity.TryReadEntryHandoff(out _, out _), Is.False);
            Assert.That(ActPreviewPlayIdentity.TryWriteReturnHandoff(_target), Is.True);
            Assert.That(ActPreviewPlayIdentity.TryWriteReturnHandoff(null), Is.False);
            Assert.That(ActPreviewPlayIdentity.TryReadReturnHandoff(out _, out _), Is.False);
        }
    }
}
