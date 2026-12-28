using System;
using System.IO;
using NUnit.Framework;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests
{
    /// <summary>根快照专用探针组件：覆盖数值、字符串、布尔、枚举、数组、对象引用等可序列化字段。</summary>
    public sealed class ActPreviewSnapshotProbe : MonoBehaviour
    {
        public enum Mode
        {
            Idle = 0,
            Running = 1,
            Frozen = 2
        }

        public float speed = 1.5f;
        public double ratio = 0.25;
        public int count = 7;
        public string label = "initial";
        public bool flag = true;
        public Vector3 offset = new Vector3(1f, 2f, 3f);
        public int[] numbers = { 1, 2, 3 };
        public Mode mode = Mode.Running;
        public Material material;
        public Transform reference;
    }

    /// <summary>
    /// Ticket 07：目标根完整可序列化状态快照 <see cref="ActPreviewRootSnapshot"/> 的 EditMode 探针：
    /// 覆盖激活状态、Transform、根上全部组件启用状态与可序列化字段（含 Animator/Rigidbody 与自定义字段）、
    /// 根上增删组件；不覆盖子对象/兄弟对象；场景 Prefab 实例恢复后链接仍成立；不进 Undo；还原后标脏场景。
    /// </summary>
    [TestFixture]
    public class ActPreviewRootSnapshotTests
    {
        private ActPreviewSceneScope _scope;
        private Scene _scene;

        [SetUp]
        public void SetUp()
        {
            _scope = ActPreviewSceneScope.Begin("__Act07SnapshotTests_");
            _scene = _scope.CreateWorkScene();
        }

        [TearDown]
        public void TearDown()
        {
            _scope?.End();
            _scope = null;
        }

        private GameObject NewRoot(string name)
        {
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, _scene);
            return go;
        }

        [Test]
        public void Capture_RestoresActiveSelfTransformEnabledFieldsAnimatorAndRootMetadata()
        {
            var target = NewRoot("PreviewRoot");
            target.transform.localPosition = new Vector3(1.5f, -2f, 3.25f);
            target.transform.localRotation = Quaternion.Euler(10f, 20f, 30f);
            target.transform.localScale = new Vector3(2f, 2f, 2f);
            target.layer = 5;
            target.tag = "Player";
            GameObjectUtility.SetStaticEditorFlags(target, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic);

            var probe = target.AddComponent<ActPreviewSnapshotProbe>();
            probe.speed = 2.5f;
            probe.ratio = 0.75;
            probe.count = 42;
            probe.label = "baseline";
            probe.flag = false;
            probe.offset = new Vector3(4f, 5f, 6f);
            probe.numbers = new[] { 9, 8, 7, 6 };
            probe.mode = ActPreviewSnapshotProbe.Mode.Frozen;

            var collider = target.AddComponent<BoxCollider>();
            collider.size = new Vector3(2f, 3f, 4f);
            collider.center = new Vector3(0.5f, 0.25f, -0.5f);
            collider.isTrigger = true;
            collider.enabled = false;

            var body = target.AddComponent<Rigidbody>();
            body.mass = 2.75f;
            body.isKinematic = true;
            body.useGravity = false;
            body.linearDamping = 0.4f;

            var animator = target.AddComponent<Animator>();
            animator.applyRootMotion = true;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.enabled = false;

            var snapshot = ActPreviewRootSnapshot.Capture(target);
            Assert.That(snapshot.IsTargetAlive, Is.True);
            Assert.That(snapshot.ComponentCount, Is.EqualTo(5), "根上有 Transform + 4 个组件");

            // 轮中大幅改写：Transform、字段、启用状态、根元数据、激活状态。
            target.transform.localPosition = new Vector3(-9f, 8f, 7f);
            target.transform.localRotation = Quaternion.Euler(90f, 0f, 45f);
            target.transform.localScale = new Vector3(0.5f, 3f, 1f);
            target.name = "MutatedName";
            target.layer = 0;
            target.tag = "Untagged";
            GameObjectUtility.SetStaticEditorFlags(target, 0);
            target.SetActive(false);

            probe.speed = -1f;
            probe.ratio = -0.5;
            probe.count = 0;
            probe.label = "mutated";
            probe.flag = true;
            probe.offset = Vector3.zero;
            probe.numbers = new[] { 0 };
            probe.mode = ActPreviewSnapshotProbe.Mode.Idle;

            collider.size = Vector3.one;
            collider.center = Vector3.zero;
            collider.isTrigger = false;
            collider.enabled = true;

            body.mass = 0.1f;
            body.isKinematic = false;
            body.useGravity = true;

            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.CullCompletely;
            animator.enabled = true;

            Assert.That(snapshot.Restore(), Is.True);

            Assert.That(target.activeSelf, Is.True, "激活状态回到基线");
            Assert.That(target.name, Is.EqualTo("PreviewRoot"));
            Assert.That(target.layer, Is.EqualTo(5));
            Assert.That(target.tag, Is.EqualTo("Player"));
            Assert.That(GameObjectUtility.GetStaticEditorFlags(target),
                Is.EqualTo(StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic));
            Assert.That(target.transform.localPosition, Is.EqualTo(new Vector3(1.5f, -2f, 3.25f)));
            Assert.That(Quaternion.Angle(target.transform.localRotation, Quaternion.Euler(10f, 20f, 30f)), Is.LessThan(0.01f));
            Assert.That(target.transform.localScale, Is.EqualTo(new Vector3(2f, 2f, 2f)));

            var restoredProbe = target.GetComponent<ActPreviewSnapshotProbe>();
            Assert.That(restoredProbe, Is.SameAs(probe), "仍存活的组件应原地回写（同一实例）");
            Assert.That(restoredProbe.speed, Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(restoredProbe.ratio, Is.EqualTo(0.75).Within(1e-9));
            Assert.That(restoredProbe.count, Is.EqualTo(42));
            Assert.That(restoredProbe.label, Is.EqualTo("baseline"));
            Assert.That(restoredProbe.flag, Is.False);
            Assert.That(restoredProbe.offset, Is.EqualTo(new Vector3(4f, 5f, 6f)));
            Assert.That(restoredProbe.numbers, Is.EqualTo(new[] { 9, 8, 7, 6 }));
            Assert.That(restoredProbe.mode, Is.EqualTo(ActPreviewSnapshotProbe.Mode.Frozen));

            var restoredCollider = target.GetComponent<BoxCollider>();
            Assert.That(restoredCollider, Is.SameAs(collider));
            Assert.That(restoredCollider.size, Is.EqualTo(new Vector3(2f, 3f, 4f)));
            Assert.That(restoredCollider.center, Is.EqualTo(new Vector3(0.5f, 0.25f, -0.5f)));
            Assert.That(restoredCollider.isTrigger, Is.True);
            Assert.That(restoredCollider.enabled, Is.False, "组件启用状态回到基线（false）");

            var restoredBody = target.GetComponent<Rigidbody>();
            Assert.That(restoredBody, Is.SameAs(body));
            Assert.That(restoredBody.mass, Is.EqualTo(2.75f).Within(1e-5f));
            Assert.That(restoredBody.isKinematic, Is.True);
            Assert.That(restoredBody.useGravity, Is.False);
            Assert.That(restoredBody.linearDamping, Is.EqualTo(0.4f).Within(1e-5f));

            var restoredAnimator = target.GetComponent<Animator>();
            Assert.That(restoredAnimator, Is.SameAs(animator));
            Assert.That(restoredAnimator.applyRootMotion, Is.True);
            Assert.That(restoredAnimator.cullingMode, Is.EqualTo(AnimatorCullingMode.AlwaysAnimate));
            Assert.That(restoredAnimator.enabled, Is.False, "Animator 启用状态回到基线（false）");
        }

        [Test]
        public void Restore_BringsBackInactiveSelfWithoutEnabling()
        {
            var target = NewRoot("InactiveTarget");
            target.AddComponent<ActPreviewTestTarget>();
            target.SetActive(false);

            var snapshot = ActPreviewRootSnapshot.Capture(target);
            target.SetActive(true);
            target.GetComponent<ActPreviewTestTarget>().speed = 99f;
            Assert.That(snapshot.Restore(), Is.True);

            Assert.That(target.activeSelf, Is.False, "基线未激活的根应还原为未激活");
            Assert.That(target.GetComponent<ActPreviewTestTarget>().speed, Is.EqualTo(1f));
        }

        [Test]
        public void Restore_RemovesAddedRootComponents_RecreatesRemovedOnes_AndLeavesChildrenAndSiblingsAlone()
        {
            var target = NewRoot("RootWithCapsule");
            var probe = target.AddComponent<ActPreviewTestTarget>();
            probe.speed = 3.25f;
            var capsule = target.AddComponent<CapsuleCollider>();
            capsule.radius = 0.75f;
            capsule.height = 2.5f;
            capsule.center = new Vector3(0f, 0.5f, 0f);

            var child = new GameObject("ChildObject");
            child.transform.SetParent(target.transform, false);
            child.transform.localPosition = new Vector3(1f, 0f, 0f);
            var childProbe = child.AddComponent<ActPreviewTestTarget>();
            childProbe.speed = 5f;
            var childBox = child.AddComponent<BoxCollider>();
            childBox.size = new Vector3(0.5f, 0.5f, 0.5f);

            var sibling = NewRoot("SiblingObject");
            sibling.transform.localPosition = new Vector3(7f, 0f, 0f);
            var siblingProbe = sibling.AddComponent<ActPreviewTestTarget>();
            siblingProbe.speed = 8f;

            var snapshot = ActPreviewRootSnapshot.Capture(target);

            // 轮中：根上新增组件、删掉原有胶囊；子对象与兄弟对象手工改动。
            var added = target.AddComponent<BoxCollider>();
            target.AddComponent<Rigidbody>();
            UnityEngine.Object.DestroyImmediate(capsule);
            probe.speed = 0f;

            child.transform.localPosition = new Vector3(9f, 9f, 9f);
            childProbe.speed = 77f;
            childBox.size = Vector3.one;
            UnityEngine.Object.DestroyImmediate(childBox);
            child.AddComponent<Rigidbody>();

            sibling.transform.localPosition = new Vector3(-8f, 0f, 0f);
            siblingProbe.speed = 88f;

            Assert.That(snapshot.Restore(), Is.True);

            Assert.That(added == null, Is.True, "轮中新增的 BoxCollider 应被移除");
            Assert.That(target.GetComponent<BoxCollider>(), Is.Null);
            Assert.That(target.GetComponent<Rigidbody>(), Is.Null);
            Assert.That(target.GetComponents<Component>().Length, Is.EqualTo(3),
                "根上应回到 Transform + ActPreviewTestTarget + CapsuleCollider 三个组件");

            var recreated = target.GetComponent<CapsuleCollider>();
            Assert.That(recreated, Is.Not.Null, "轮中被删的原组件应按原类型重建");
            Assert.That(recreated, Is.Not.SameAs(capsule), "重建的是新实例（原实例已销毁）");
            Assert.That(recreated.radius, Is.EqualTo(0.75f).Within(1e-5f));
            Assert.That(recreated.height, Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(recreated.center, Is.EqualTo(new Vector3(0f, 0.5f, 0f)));
            Assert.That(target.GetComponent<ActPreviewTestTarget>().speed, Is.EqualTo(3.25f).Within(1e-5f));

            // 子对象与兄弟对象不被根快照还原。
            Assert.That(child.transform.localPosition, Is.EqualTo(new Vector3(9f, 9f, 9f)), "子对象位置不属于根快照");
            Assert.That(childProbe.speed, Is.EqualTo(77f), "子对象字段不属于根快照");
            Assert.That(child.GetComponent<BoxCollider>(), Is.Null, "子对象上被删的组件不被根快照重建");
            Assert.That(child.GetComponent<Rigidbody>(), Is.Not.Null, "子对象上新增的组件不被根快照移除");
            Assert.That(sibling.transform.localPosition, Is.EqualTo(new Vector3(-8f, 0f, 0f)));
            Assert.That(siblingProbe.speed, Is.EqualTo(88f));
            Assert.That(target.transform.childCount, Is.EqualTo(1), "快照不增删子对象");
        }

        [Test]
        public void Restore_KeepsScenePrefabInstanceLinked_AndRestoresInstanceFields()
        {
            var sourceRoot = new GameObject("ProbePrefabRoot");
            sourceRoot.transform.localPosition = new Vector3(1f, 1f, 1f);
            var sourceBox = sourceRoot.AddComponent<BoxCollider>();
            sourceBox.size = new Vector3(2f, 2f, 2f);
            var sourceBody = sourceRoot.AddComponent<Rigidbody>();
            sourceBody.mass = 2f;
            var sourceChild = new GameObject("PrefabChild");
            sourceChild.transform.SetParent(sourceRoot.transform, false);

            var prefabPath = _scope.TempFolder + "/ProbePrefab.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(sourceRoot, prefabPath);
            Assert.That(prefab, Is.Not.Null, "夹具：无法保存临时 Prefab 资产");
            UnityEngine.Object.DestroyImmediate(sourceRoot);

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, _scene);
            Assert.That(instance, Is.Not.Null);
            instance.transform.localPosition = new Vector3(5f, 6f, 7f);
            instance.transform.localRotation = Quaternion.Euler(0f, 0f, 25f);
            var instanceBox = instance.GetComponent<BoxCollider>();
            instanceBox.size = new Vector3(3f, 4f, 5f);
            var instanceBody = instance.GetComponent<Rigidbody>();
            instanceBody.mass = 6.5f;
            instanceBody.useGravity = false;

            var snapshot = ActPreviewRootSnapshot.Capture(instance);

            // 轮中：改实例字段/Transform、禁用组件、在实例根上增删组件。
            instance.transform.localPosition = new Vector3(-4f, 0f, 0f);
            instance.transform.localRotation = Quaternion.identity;
            instanceBox.size = Vector3.one;
            instanceBox.enabled = false;
            instanceBody.mass = 0.5f;
            instanceBody.useGravity = true;
            var addedCapsule = instance.AddComponent<CapsuleCollider>();
            UnityEngine.Object.DestroyImmediate(instanceBox);

            Assert.That(snapshot.Restore(), Is.True);

            Assert.That(PrefabUtility.IsPartOfPrefabInstance(instance), Is.True, "Prefab 实例身份保持");
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(instance), Is.Not.Null, "根仍能对应回 Prefab 源对象");
            Assert.That(PrefabUtility.GetPrefabInstanceStatus(instance), Is.EqualTo(PrefabInstanceStatus.Connected),
                "Prefab 实例连接状态仍为 Connected");
            Assert.That(addedCapsule == null, Is.True);
            Assert.That(instance.GetComponent<CapsuleCollider>(), Is.Null, "轮中新增到实例根的组件被移除");
            Assert.That(instance.transform.localPosition, Is.EqualTo(new Vector3(5f, 6f, 7f)));
            Assert.That(Quaternion.Angle(instance.transform.localRotation, Quaternion.Euler(0f, 0f, 25f)), Is.LessThan(0.01f));
            var restoredBody = instance.GetComponent<Rigidbody>();
            Assert.That(restoredBody, Is.SameAs(instanceBody), "实例根上已有 Rigidbody 应原地回写");
            Assert.That(restoredBody.mass, Is.EqualTo(6.5f).Within(1e-5f), "Prefab 实例覆盖字段回到基线值");
            Assert.That(restoredBody.useGravity, Is.False);

            var restoredBox = instance.GetComponent<BoxCollider>();
            Assert.That(restoredBox, Is.Not.Null, "被删的实例根组件应按原类型重建");
            Assert.That(restoredBox.size, Is.EqualTo(new Vector3(3f, 4f, 5f)));
            Assert.That(restoredBox.enabled, Is.True);
            Assert.That(instance.GetComponents<BoxCollider>().Length, Is.EqualTo(1), "不得重复挂两个 BoxCollider");
            Assert.That(instance.transform.childCount, Is.EqualTo(1), "根快照不增删 Prefab 实例的子对象");
        }

        [Test]
        public void Capture_IsReadOnly_DoesNotDirtyOrAddUndo_RestoreMarksSceneDirtyWithoutUndo()
        {
            var target = NewRoot("UndoTarget");
            target.AddComponent<ActPreviewTestTarget>();
            Assert.That(EditorSceneManager.SaveScene(_scene, _scope.WorkScenePath), Is.True);
            Assert.That(_scene.isDirty, Is.False);

            var undoGroupBefore = Undo.GetCurrentGroup();
            var snapshot = ActPreviewRootSnapshot.Capture(target);
            Assert.That(_scene.isDirty, Is.False, "捕获只读：不得把干净场景标脏");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroupBefore), "捕获不得新增 Undo 组");

            // 轮中手改（造成脏标记）后保存，让场景重新干净，再还原：还原必须显式标脏。
            target.transform.localPosition = new Vector3(9f, 9f, 9f);
            target.GetComponent<ActPreviewTestTarget>().speed = 5f;
            Assert.That(EditorSceneManager.SaveScene(_scene, _scope.WorkScenePath), Is.True);
            Assert.That(_scene.isDirty, Is.False);

            var undoBeforeRestore = Undo.GetCurrentGroup();
            Assert.That(snapshot.Restore(), Is.True);
            Assert.That(_scene.isDirty, Is.True, "还原后必须显式把目标所在场景标脏");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoBeforeRestore),
                "还原不得登记 Undo 组（不进 Undo 栈）");
            Assert.That(target.transform.localPosition, Is.EqualTo(Vector3.zero));
            Assert.That(target.GetComponent<ActPreviewTestTarget>().speed, Is.EqualTo(1f));
        }

        [Test]
        public void Capture_ExcludesTemporaryComponent_AndRestoreRemovesItAsUnexpected()
        {
            var target = NewRoot("TempRunnerTarget");
            target.AddComponent<ActPreviewTestTarget>();

            // 模拟预览临时挂载的组件：不在快照里。
            var temp = target.AddComponent<CapsuleCollider>();
            var snapshot = ActPreviewRootSnapshot.Capture(target, exclude: temp);
            Assert.That(snapshot.ComponentCount, Is.EqualTo(2), "排除临时组件后只记录 Transform + 业务组件");

            target.GetComponent<ActPreviewTestTarget>().speed = 3f;
            Assert.That(snapshot.Restore(), Is.True);
            Assert.That(target.GetComponent<CapsuleCollider>() == null, Is.True,
                "未清理的临时组件在还原时作为「快照外的根组件」兜底移除");
            Assert.That(target.GetComponent<ActPreviewTestTarget>().speed, Is.EqualTo(1f));
        }

        [Test]
        public void Restore_WhenTargetDestroyed_ReturnsFalseWithoutThrowing()
        {
            var target = NewRoot("DoomedTarget");
            target.AddComponent<ActPreviewTestTarget>();
            var snapshot = ActPreviewRootSnapshot.Capture(target);
            UnityEngine.Object.DestroyImmediate(target);

            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"\[ActPreviewRootSnapshot\] 目标对象已销毁"));
            var result = true;
            Assert.DoesNotThrow(() => result = snapshot.Restore());
            Assert.That(result, Is.False, "目标已销毁时应安全返回 false 而不是抛异常");
        }

        [Test]
        public void Capture_ReferenceFields_AreRestoredWhenTargetsStillExist()
        {
            var material = new Material(Shader.Find("Sprites/Default"));
            var reference = new GameObject("ReferencedObject").transform;
            try
            {
                var target = NewRoot("ReferenceTarget");
                var probe = target.AddComponent<ActPreviewSnapshotProbe>();
                probe.material = material;
                probe.reference = reference;
                var snapshot = ActPreviewRootSnapshot.Capture(target);

                probe.material = null;
                probe.reference = null;
                Assert.That(snapshot.Restore(), Is.True);

                var restored = target.GetComponent<ActPreviewSnapshotProbe>();
                Assert.That(restored.material, Is.SameAs(material), "对象引用字段（资产）应回到快照中的同一引用");
                Assert.That(restored.reference, Is.SameAs(reference), "场景对象引用字段应回到快照中的同一引用");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(material);
            }
        }
    }
}
