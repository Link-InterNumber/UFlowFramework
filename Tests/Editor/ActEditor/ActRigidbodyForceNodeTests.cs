using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 09「物理 / Rigidbody 受力」与「物理 / Rigidbody2D 受力」EditMode 结构契约：
    ///  - 节点发现/默认值/PlayModeOnly 标记；两个独立内置节点归入「物理」分类；
    ///  - 校验：非法 mode × forceMode 组合、非法枚举值、缺 Rigidbody / Rigidbody2D、3D 运动学刚体（isKinematic）与
    ///    2D 禁用模拟 / 非 Dynamic 刚体、零向量 Warning（3D 全零 / 2D XY 零）、force / point 非有限值、usePoint 关闭时
    ///    不检查 point、force 节点可跨轨道重叠且不占动画/Transform 冲突通道；
    ///  - Play 拒绝非法配置（带轨道/节点定位的 Error、不进入 Playing、不施力）；零向量 Warning 不阻塞；
    ///  - EditMode 门控：物理步钩子被调用但绝不调用 AddForce、不改速度/位置（真实物理由 PlayMode 实测）。
    /// 说明：Unity 6000 里同一个 GameObject 不能同时挂 Rigidbody 与 Rigidbody2D（AddComponent 会报 component 冲突），
    /// 因此 3D / 2D 的校验与运行目标在测试中分别是带 Rigidbody 或 Rigidbody2D 的独立 GameObject（与真实 3D/2D 角色一致）。
    /// </summary>
    public class ActRigidbodyForceNodeTests : ActRuntimeTestBase
    {
        private ActAsset _asset3D;
        private ActAsset _asset2D;
        private GameObject _target3D;
        private GameObject _target2D;
        private Rigidbody _body3D;
        private Rigidbody2D _body2D;
        private ActRunner _runner3D;
        private ActRunner _runner2D;

        [SetUp]
        public void ForceSetUp()
        {
            ActRigidbodyForceNode.ResetDiagnostics();
            ActRigidbody2DForceNode.ResetDiagnostics();
            _asset3D = ActAsset.CreateNew();
            _asset3D.tracks.Clear();
            _asset2D = ActAsset.CreateNew();
            _asset2D.tracks.Clear();
            _target3D = NewGameObject("Act09_3DTarget");
            _body3D = _target3D.AddComponent<Rigidbody>();
            _body3D.useGravity = false;
            _runner3D = _target3D.AddComponent<ActRunner>();
            _runner3D.AutoUpdate = false;
            _target2D = NewGameObject("Act09_2DTarget");
            _body2D = _target2D.AddComponent<Rigidbody2D>();
            _body2D.gravityScale = 0f;
            _runner2D = _target2D.AddComponent<ActRunner>();
            _runner2D.AutoUpdate = false;
        }

        [TearDown]
        public void ForceTearDown()
        {
            ActRigidbodyForceNode.ResetDiagnostics();
            ActRigidbody2DForceNode.ResetDiagnostics();
            DestroyAsset(ref _asset3D);
            DestroyAsset(ref _asset2D);
            if (_runner3D != null)
            {
                _runner3D.Dispose();
            }

            if (_runner2D != null)
            {
                _runner2D.Dispose();
            }

            _runner3D = null;
            _runner2D = null;
            _body3D = null;
            _body2D = null;
            _target3D = null;
            _target2D = null;
        }

        private static void DestroyAsset(ref ActAsset asset)
        {
            if (asset != null)
            {
                UnityEngine.Object.DestroyImmediate(asset);
                asset = null;
            }
        }

        // ---------------------------------------------------------------- 构造辅助

        private static void Add3D(ActAsset asset, ActNode node)
        {
            var track = ActTrack.CreateDefault(asset.tracks.Count + 1);
            track.nodes.Add(node);
            asset.tracks.Add(track);
        }

        private static void Add2D(ActAsset asset, ActNode node)
        {
            Add3D(asset, node);
        }

        private static ActRigidbodyForceNode Force3D(string id, float start = 0f, float length = 1f,
            ActForceApplyMode mode = ActForceApplyMode.Continuous, ForceMode forceMode = ForceMode.Force,
            Vector3? force = null, bool usePoint = false, Vector3? point = null)
        {
            return new ActRigidbodyForceNode
            {
                id = id,
                start = start,
                length = length,
                mode = mode,
                forceMode = forceMode,
                force = force ?? new Vector3(10f, 0f, 0f),
                usePoint = usePoint,
                point = point ?? Vector3.zero
            };
        }

        private static ActRigidbody2DForceNode Force2D(string id, float start = 0f, float length = 1f,
            ActForceApplyMode mode = ActForceApplyMode.Continuous, ActForceMode2D forceMode = ActForceMode2D.Force,
            Vector3? force = null, bool usePoint = false, Vector3? point = null)
        {
            return new ActRigidbody2DForceNode
            {
                id = id,
                start = start,
                length = length,
                mode = mode,
                forceMode = forceMode,
                force = force ?? new Vector3(10f, 0f, 0f),
                usePoint = usePoint,
                point = point ?? Vector3.zero
            };
        }

        private static List<ActProblem> Errors(IReadOnlyList<ActProblem> problems)
        {
            return problems.Where(p => p.IsError).ToList();
        }

        private static List<ActProblem> Warnings(IReadOnlyList<ActProblem> problems)
        {
            return problems.Where(p => !p.IsError).ToList();
        }

        private static ActAsset AssetWith(params ActNode[] nodes)
        {
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            for (var i = 0; i < nodes.Length; i++)
            {
                Add3D(asset, nodes[i]);
            }

            return asset;
        }

        // ---------------------------------------------------------------- 发现 / 默认值

        [Test]
        public void Discovery_BothNodes_AreIndependentBuiltInPhysicsNodes_PlayModeOnly()
        {
            var descriptor3D = ActNodeRegistry.Find<ActRigidbodyForceNode>();
            var descriptor2D = ActNodeRegistry.Find<ActRigidbody2DForceNode>();
            Assert.That(descriptor3D, Is.Not.Null, "Rigidbody 受力必须被 [ActNode] 自动发现。");
            Assert.That(descriptor2D, Is.Not.Null, "Rigidbody2D 受力必须被 [ActNode] 自动发现。");
            Assert.That(descriptor3D.NodeType, Is.EqualTo(typeof(ActRigidbodyForceNode)));
            Assert.That(descriptor2D.NodeType, Is.EqualTo(typeof(ActRigidbody2DForceNode)));
            Assert.That(typeof(ActRigidbodyForceNode).IsAssignableFrom(typeof(ActRigidbody2DForceNode)), Is.False,
                "3D 与 2D 受力必须是两个独立节点类。");
            Assert.That(typeof(ActRigidbody2DForceNode).IsAssignableFrom(typeof(ActRigidbodyForceNode)), Is.False);

            Assert.That(descriptor3D.Category, Is.EqualTo("物理"));
            Assert.That(descriptor2D.Category, Is.EqualTo("物理"));
            Assert.That(descriptor3D.DisplayName, Is.EqualTo("Rigidbody 受力"));
            Assert.That(descriptor2D.DisplayName, Is.EqualTo("Rigidbody2D 受力"));
            Assert.That(descriptor3D.Description, Does.Contain("需 Play 模式预览"));
            Assert.That(descriptor2D.Description, Does.Contain("需 Play 模式预览"));
            Assert.That(descriptor3D.PlayModeOnly, Is.True);
            Assert.That(descriptor2D.PlayModeOnly, Is.True);
            Assert.That(descriptor3D.PlayModePreviewMarker, Is.EqualTo("需 Play 模式预览"));
            Assert.That(descriptor2D.PlayModePreviewMarker, Is.EqualTo("需 Play 模式预览"));

            Assert.That(ActNodeRegistry.Categories, Does.Contain("物理"));
            Assert.That(ActNodeRegistry.Categories, Is.Ordered.Using<string>(StringComparer.Ordinal));
            var physics = ActNodeRegistry.Search("物理", "").Select(d => d.NodeType).ToList();
            Assert.That(physics, Does.Contain(typeof(ActRigidbodyForceNode)));
            Assert.That(physics, Does.Contain(typeof(ActRigidbody2DForceNode)));
            Assert.That(ActNodeRegistry.Search(null, "rigidbody2d").Select(d => d.NodeType),
                Does.Contain(typeof(ActRigidbody2DForceNode)));
            var torqueSearch = ActNodeRegistry.Search(null, "力矩").Select(d => d.NodeType).ToList();
            Assert.That(torqueSearch, Does.Contain(typeof(ActRigidbodyForceNode)));
            Assert.That(torqueSearch, Does.Contain(typeof(ActRigidbody2DForceNode)));

            Assert.That(ActNodeRegistry.IsPlayModeOnly(new ActRigidbodyForceNode()), Is.True);
            Assert.That(ActNodeRegistry.IsPlayModeOnly(new ActRigidbody2DForceNode()), Is.True);
            Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(new ActRigidbodyForceNode()), Is.EqualTo("需 Play 模式预览"));
            Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(new ActRigidbody2DForceNode()), Is.EqualTo("需 Play 模式预览"));
            Assert.That(ActNodeDescriptor.PlayModePreviewText, Is.EqualTo("需 Play 模式预览"));
        }

        [Test]
        public void Defaults_MatchContract_ForBothNodes()
        {
            var node3D = new ActRigidbodyForceNode();
            Assert.That(node3D.mode, Is.EqualTo(ActForceApplyMode.Continuous));
            Assert.That(node3D.forceMode, Is.EqualTo(ForceMode.Force));
            Assert.That(node3D.force, Is.EqualTo(Vector3.zero));
            Assert.That(node3D.usePoint, Is.False);
            Assert.That(node3D.point, Is.EqualTo(Vector3.zero));

            var node2D = new ActRigidbody2DForceNode();
            Assert.That(node2D.mode, Is.EqualTo(ActForceApplyMode.Continuous));
            Assert.That(node2D.forceMode, Is.EqualTo(ActForceMode2D.Force));
            Assert.That(node2D.force, Is.EqualTo(Vector3.zero));
            Assert.That(node2D.usePoint, Is.False);
            Assert.That(node2D.point, Is.EqualTo(Vector3.zero));

            Assert.That(Enum.GetNames(typeof(ActForceApplyMode)), Is.EquivalentTo(new[] { "Continuous", "Instant" }));
            Assert.That(Enum.GetNames(typeof(ActForceMode2D)),
                Is.EquivalentTo(new[] { "Force", "Acceleration", "Impulse", "VelocityChange" }));
            Assert.That(Enum.GetNames(typeof(ForceMode)),
                Is.EquivalentTo(new[] { "Force", "Acceleration", "Impulse", "VelocityChange" }));
        }

        // ---------------------------------------------------------------- 合法组合

        [Test]
        public void Validation_3D_AllValidModeForceModeCombinations_HaveNoProblems()
        {
            Add3D(_asset3D, Force3D("cont-force", mode: ActForceApplyMode.Continuous, forceMode: ForceMode.Force));
            Add3D(_asset3D, Force3D("cont-accel", mode: ActForceApplyMode.Continuous, forceMode: ForceMode.Acceleration));
            Add3D(_asset3D, Force3D("inst-impulse", mode: ActForceApplyMode.Instant, forceMode: ForceMode.Impulse));
            Add3D(_asset3D, Force3D("inst-vel", mode: ActForceApplyMode.Instant, forceMode: ForceMode.VelocityChange));

            var problems = ActValidator.Validate(_asset3D, _target3D);
            Assert.That(problems, Is.Empty, DescribeProblems(problems));
        }

        [Test]
        public void Validation_2D_AllValidModeForceModeCombinations_HaveNoProblems()
        {
            Add2D(_asset2D, Force2D("cont-force", mode: ActForceApplyMode.Continuous, forceMode: ActForceMode2D.Force));
            Add2D(_asset2D, Force2D("cont-accel", mode: ActForceApplyMode.Continuous, forceMode: ActForceMode2D.Acceleration));
            Add2D(_asset2D, Force2D("inst-impulse", mode: ActForceApplyMode.Instant, forceMode: ActForceMode2D.Impulse));
            Add2D(_asset2D, Force2D("inst-vel", mode: ActForceApplyMode.Instant, forceMode: ActForceMode2D.VelocityChange));

            var problems = ActValidator.Validate(_asset2D, _target2D);
            Assert.That(problems, Is.Empty, DescribeProblems(problems));
        }

        // ---------------------------------------------------------------- 非法组合 / 枚举

        [Test]
        public void Validation_3D_InvalidModeForceModeCombinations_ReportLocatedErrors()
        {
            var cases = new[]
            {
                new { Id = "cont-impulse", Mode = ActForceApplyMode.Continuous, ForceMode = ForceMode.Impulse },
                new { Id = "cont-vel", Mode = ActForceApplyMode.Continuous, ForceMode = ForceMode.VelocityChange },
                new { Id = "inst-force", Mode = ActForceApplyMode.Instant, ForceMode = ForceMode.Force },
                new { Id = "inst-accel", Mode = ActForceApplyMode.Instant, ForceMode = ForceMode.Acceleration }
            };
            for (var i = 0; i < cases.Length; i++)
            {
                Add3D(_asset3D, Force3D(cases[i].Id, mode: cases[i].Mode, forceMode: cases[i].ForceMode));
            }

            var problems = ActValidator.Validate(_asset3D, _target3D);
            var errors = Errors(problems);
            Assert.That(errors.Count, Is.EqualTo(4), DescribeProblems(problems));
            Assert.That(Warnings(problems), Is.Empty, DescribeProblems(problems));
            for (var i = 0; i < cases.Length; i++)
            {
                var error = errors.Single(e => e.TrackIndex == i);
                Assert.That(error.NodeIndex, Is.EqualTo(0));
                Assert.That(error.NodeId, Is.EqualTo(cases[i].Id));
                Assert.That(error.Message, Does.Contain("组合非法").And.Contain(cases[i].Mode.ToString()));
                Assert.That(error.Message, Does.Contain(cases[i].ForceMode.ToString()));
            }
        }

        [Test]
        public void Validation_2D_InvalidModeForceModeCombinations_ReportLocatedErrors()
        {
            var cases = new[]
            {
                new { Id = "cont-impulse", Mode = ActForceApplyMode.Continuous, ForceMode = ActForceMode2D.Impulse },
                new { Id = "cont-vel", Mode = ActForceApplyMode.Continuous, ForceMode = ActForceMode2D.VelocityChange },
                new { Id = "inst-force", Mode = ActForceApplyMode.Instant, ForceMode = ActForceMode2D.Force },
                new { Id = "inst-accel", Mode = ActForceApplyMode.Instant, ForceMode = ActForceMode2D.Acceleration }
            };
            for (var i = 0; i < cases.Length; i++)
            {
                Add2D(_asset2D, Force2D(cases[i].Id, mode: cases[i].Mode, forceMode: cases[i].ForceMode));
            }

            var problems = ActValidator.Validate(_asset2D, _target2D);
            var errors = Errors(problems);
            Assert.That(errors.Count, Is.EqualTo(4), DescribeProblems(problems));
            Assert.That(Warnings(problems), Is.Empty, DescribeProblems(problems));
            for (var i = 0; i < cases.Length; i++)
            {
                var error = errors.Single(e => e.TrackIndex == i);
                Assert.That(error.NodeIndex, Is.EqualTo(0));
                Assert.That(error.NodeId, Is.EqualTo(cases[i].Id));
                Assert.That(error.Message, Does.Contain("组合非法").And.Contain(cases[i].Mode.ToString()));
                Assert.That(error.Message, Does.Contain(cases[i].ForceMode.ToString()));
            }
        }

        [Test]
        public void Validation_InvalidEnumValues_ReportErrors_InsteadOfSilentlyIgnoring()
        {
            Add3D(_asset3D, Force3D("bad-mode-3d", mode: (ActForceApplyMode)7));
            Add3D(_asset3D, Force3D("bad-forcemode-3d", forceMode: (ForceMode)42));
            Add2D(_asset2D, Force2D("bad-mode-2d", mode: (ActForceApplyMode)9));
            Add2D(_asset2D, Force2D("bad-forcemode-2d", forceMode: (ActForceMode2D)77));

            var errors3D = Errors(ActValidator.Validate(_asset3D, _target3D));
            Assert.That(errors3D.Count, Is.EqualTo(2), DescribeProblems(ActValidator.Validate(_asset3D, _target3D)));
            Assert.That(errors3D.Single(e => e.NodeId == "bad-mode-3d").Message, Does.Contain("mode 非法"));
            Assert.That(errors3D.Single(e => e.NodeId == "bad-forcemode-3d").Message, Does.Contain("forceMode 非法"));

            var errors2D = Errors(ActValidator.Validate(_asset2D, _target2D));
            Assert.That(errors2D.Count, Is.EqualTo(2), DescribeProblems(ActValidator.Validate(_asset2D, _target2D)));
            Assert.That(errors2D.Single(e => e.NodeId == "bad-mode-2d").Message, Does.Contain("mode 非法"));
            Assert.That(errors2D.Single(e => e.NodeId == "bad-forcemode-2d").Message, Does.Contain("forceMode 非法"));
        }

        // ---------------------------------------------------------------- 组件检查

        [Test]
        public void Validation_MissingComponents_ReportErrors_ForEachTarget()
        {
            Add3D(_asset3D, Force3D("needs-rb"));
            Add2D(_asset2D, Force2D("needs-rb2d"));

            // 目标没有任何刚体：3D 报缺 Rigidbody、2D 报缺 Rigidbody2D（消息互不混淆）。
            var problems3D = ActValidator.Validate(_asset3D, Target);
            var errors3D = Errors(problems3D);
            Assert.That(errors3D.Count, Is.EqualTo(1), DescribeProblems(problems3D));
            Assert.That(errors3D[0].NodeId, Is.EqualTo("needs-rb"));
            Assert.That(errors3D[0].Message, Does.Contain("缺少 Rigidbody"));
            Assert.That(errors3D[0].Message.Contains("Rigidbody2D"), Is.False);

            var problems2D = ActValidator.Validate(_asset2D, Target);
            var errors2D = Errors(problems2D);
            Assert.That(errors2D.Count, Is.EqualTo(1), DescribeProblems(problems2D));
            Assert.That(errors2D[0].NodeId, Is.EqualTo("needs-rb2d"));
            Assert.That(errors2D[0].Message, Does.Contain("缺少 Rigidbody2D"));

            // 3D 目标（只有 Rigidbody）：3D 节点合法；2D 节点仍报缺 Rigidbody2D（Rigidbody 不能当 Rigidbody2D 用）。
            Assert.That(ActValidator.Validate(_asset3D, _target3D), Is.Empty);
            var twoDOn3DTarget = Errors(ActValidator.Validate(_asset2D, _target3D));
            Assert.That(twoDOn3DTarget.Count, Is.EqualTo(1), DescribeProblems(ActValidator.Validate(_asset2D, _target3D)));
            Assert.That(twoDOn3DTarget[0].Message, Does.Contain("缺少 Rigidbody2D"));

            // 2D 目标（只有 Rigidbody2D）：2D 节点合法；3D 节点报缺 Rigidbody。
            Assert.That(ActValidator.Validate(_asset2D, _target2D), Is.Empty);
            var threeDOn2DTarget = Errors(ActValidator.Validate(_asset3D, _target2D));
            Assert.That(threeDOn2DTarget.Count, Is.EqualTo(1), DescribeProblems(ActValidator.Validate(_asset3D, _target2D)));
            Assert.That(threeDOn2DTarget[0].Message, Does.Contain("缺少 Rigidbody"));

            // 没有目标（编辑器未绑定目标时的校验）：无法检查组件，不应误报缺组件。
            Assert.That(Errors(ActValidator.Validate(_asset3D, null)), Is.Empty);
            Assert.That(Errors(ActValidator.Validate(_asset2D, null)), Is.Empty);
        }

        [Test]
        public void Validation_3D_KinematicRigidbody_ReportsDisabledForceError()
        {
            Add3D(_asset3D, Force3D("kinematic-3d"));
            _body3D.isKinematic = true;
            var errors = Errors(ActValidator.Validate(_asset3D, _target3D));
            Assert.That(errors.Count, Is.EqualTo(1), DescribeProblems(ActValidator.Validate(_asset3D, _target3D)));
            Assert.That(errors[0].NodeId, Is.EqualTo("kinematic-3d"));
            Assert.That(errors[0].Message, Does.Contain("Rigidbody 已禁用").And.Contain("isKinematic"));

            _body3D.isKinematic = false;
            Assert.That(ActValidator.Validate(_asset3D, _target3D), Is.Empty);
        }

        [Test]
        public void Validation_2D_DisabledSimulation_AndNonDynamicBodyTypes_ReportErrors()
        {
            Add2D(_asset2D, Force2D("disabled-2d"));

            _body2D.simulated = false;
            var errors = Errors(ActValidator.Validate(_asset2D, _target2D));
            Assert.That(errors.Count, Is.EqualTo(1), DescribeProblems(ActValidator.Validate(_asset2D, _target2D)));
            Assert.That(errors[0].NodeId, Is.EqualTo("disabled-2d"));
            Assert.That(errors[0].Message, Does.Contain("Rigidbody2D 已禁用").And.Contain("simulated=false"));
            _body2D.simulated = true;

            _body2D.bodyType = RigidbodyType2D.Kinematic;
            errors = Errors(ActValidator.Validate(_asset2D, _target2D));
            Assert.That(errors.Count, Is.EqualTo(1), DescribeProblems(ActValidator.Validate(_asset2D, _target2D)));
            Assert.That(errors[0].Message, Does.Contain("Rigidbody2D 已禁用施力").And.Contain("Kinematic"));

            _body2D.bodyType = RigidbodyType2D.Static;
            errors = Errors(ActValidator.Validate(_asset2D, _target2D));
            Assert.That(errors.Count, Is.EqualTo(1), DescribeProblems(ActValidator.Validate(_asset2D, _target2D)));
            Assert.That(errors[0].Message, Does.Contain("Rigidbody2D 已禁用施力").And.Contain("Static"));

            _body2D.bodyType = RigidbodyType2D.Dynamic;
            Assert.That(ActValidator.Validate(_asset2D, _target2D), Is.Empty);
        }

        // ---------------------------------------------------------------- 数值字段

        [Test]
        public void Validation_ZeroForce_IsWarning_NotError()
        {
            Add3D(_asset3D, Force3D("zero-3d", force: Vector3.zero));
            Add3D(_asset3D, Force3D("non-zero-3d", force: new Vector3(1f, 0f, 0f)));
            var problems3D = ActValidator.Validate(_asset3D, _target3D);
            Assert.That(Errors(problems3D), Is.Empty, DescribeProblems(problems3D));
            Assert.That(Warnings(problems3D).Count, Is.EqualTo(1), DescribeProblems(problems3D));
            Assert.That(Warnings(problems3D)[0].NodeId, Is.EqualTo("zero-3d"));
            Assert.That(Warnings(problems3D)[0].Message, Does.Contain("零向量"));

            Add2D(_asset2D, Force2D("zero-xy-2d", force: new Vector3(0f, 0f, 5f)));
            Add2D(_asset2D, Force2D("zero-all-2d", force: Vector3.zero));
            Add2D(_asset2D, Force2D("non-zero-2d", force: new Vector3(1f, 0f, 5f)));
            var problems2D = ActValidator.Validate(_asset2D, _target2D);
            Assert.That(Errors(problems2D), Is.Empty, DescribeProblems(problems2D));
            Assert.That(Warnings(problems2D).Count, Is.EqualTo(2), DescribeProblems(problems2D));
            Assert.That(Warnings(problems2D).Count(w => w.Message.Contains("零向量")), Is.EqualTo(2));
            Assert.That(Warnings(problems2D).Any(w => w.NodeId == "non-zero-2d"), Is.False,
                "2D 只按 XY 判断零向量：Z 非零但 XY 非零不应 Warning。");
        }

        [Test]
        public void Validation_ZeroForce_WithInvalidCombination_ReportsBothErrorAndWarning()
        {
            Add3D(_asset3D, Force3D("broken", mode: ActForceApplyMode.Instant, forceMode: ForceMode.Force, force: Vector3.zero));
            var problems = ActValidator.Validate(_asset3D, _target3D);
            Assert.That(Errors(problems).Count, Is.EqualTo(1), DescribeProblems(problems));
            Assert.That(Warnings(problems).Count, Is.EqualTo(1), DescribeProblems(problems));
            Assert.That(problems.Any(p => p.IsError && p.Message.Contains("组合非法")), Is.True);
            Assert.That(problems.Any(p => !p.IsError && p.Message.Contains("零向量")), Is.True);
        }

        [Test]
        public void Validation_NonFiniteForce_IsError()
        {
            Add3D(_asset3D, Force3D("nan-3d", force: new Vector3(float.NaN, 0f, 0f)));
            Add3D(_asset3D, Force3D("inf-3d", force: new Vector3(0f, float.PositiveInfinity, 0f)));
            var errors3D = Errors(ActValidator.Validate(_asset3D, _target3D));
            Assert.That(errors3D.Count, Is.EqualTo(2), DescribeProblems(ActValidator.Validate(_asset3D, _target3D)));
            foreach (var error in errors3D)
            {
                Assert.That(error.Message, Does.Contain("force 含非法数值"), error.Message);
            }

            Add2D(_asset2D, Force2D("nan-2d", force: new Vector3(0f, float.NaN, 1f)));
            Add2D(_asset2D, Force2D("inf-z-2d", force: new Vector3(1f, 0f, float.NegativeInfinity)));
            var errors2D = Errors(ActValidator.Validate(_asset2D, _target2D));
            Assert.That(errors2D.Count, Is.EqualTo(2), DescribeProblems(ActValidator.Validate(_asset2D, _target2D)));
            foreach (var error in errors2D)
            {
                Assert.That(error.Message, Does.Contain("force 含非法数值"), error.Message);
            }
        }

        [Test]
        public void Validation_UsePoint_ChecksPointOnlyWhenEnabled_AndRequiresFiniteValues()
        {
            Add3D(_asset3D, Force3D("point-ok-3d", usePoint: true, point: new Vector3(100f, -50f, 3f)));
            Add3D(_asset3D, Force3D("point-off-nan-3d", usePoint: false, point: new Vector3(float.NaN, float.NaN, float.NaN)));
            Add3D(_asset3D, Force3D("point-nan-3d", usePoint: true, point: new Vector3(float.NaN, 1f, 2f)));
            var problems3D = ActValidator.Validate(_asset3D, _target3D);
            var errors3D = Errors(problems3D);
            Assert.That(errors3D.Count, Is.EqualTo(1), DescribeProblems(problems3D));
            Assert.That(errors3D[0].NodeId, Is.EqualTo("point-nan-3d"));
            Assert.That(errors3D[0].Message, Does.Contain("point 含非法数值"));
            Assert.That(problems3D.Any(p => p.NodeId == "point-ok-3d" || p.NodeId == "point-off-nan-3d"), Is.False,
                "usePoint 关闭时 point 不参与计算，不应因 point 非有限而报错。");

            Add2D(_asset2D, Force2D("point-ok-2d", usePoint: true, point: new Vector3(100f, -50f, 0f)));
            Add2D(_asset2D, Force2D("point-off-inf-2d", usePoint: false, point: new Vector3(0f, float.PositiveInfinity, 0f)));
            Add2D(_asset2D, Force2D("point-inf-2d", usePoint: true, point: new Vector3(1f, float.NegativeInfinity, 0f)));
            var problems2D = ActValidator.Validate(_asset2D, _target2D);
            var errors2D = Errors(problems2D);
            Assert.That(errors2D.Count, Is.EqualTo(1), DescribeProblems(problems2D));
            Assert.That(errors2D[0].NodeId, Is.EqualTo("point-inf-2d"));
            Assert.That(errors2D[0].Message, Does.Contain("point 含非法数值"));
            Assert.That(problems2D.Any(p => p.NodeId == "point-ok-2d" || p.NodeId == "point-off-inf-2d"), Is.False);
        }

        [Test]
        public void Validation_ForceNodes_OverlapAcrossTracks_WithoutConflicts()
        {
            Add3D(_asset3D, Force3D("f3d-a", 0f, 1f, force: new Vector3(5f, 0f, 0f)));
            Add3D(_asset3D, Force3D("f3d-b", 0f, 1f, mode: ActForceApplyMode.Instant, forceMode: ForceMode.Impulse,
                force: new Vector3(0f, 5f, 0f)));
            Add3D(_asset3D, Force2D("f2d-a", 0f, 1f, force: new Vector3(5f, 0f, 0f)));
            Add3D(_asset3D, Force2D("f2d-b", 0f, 1f, mode: ActForceApplyMode.Instant, forceMode: ActForceMode2D.VelocityChange,
                force: new Vector3(0f, 5f, 0f)));
            Add3D(_asset3D, new ActEventKeyNode { id = "cue", start = 0f, length = 1f, key = "cue" });

            var problems = ActValidator.Validate(_asset3D, null);
            Assert.That(problems, Is.Empty,
                "受力节点允许叠加，且不占用 Transform / 动画冲突通道：" + DescribeProblems(problems));
        }

        // ---------------------------------------------------------------- Play 门禁

        [Test]
        public void Play_InvalidForceConfiguration_DisablesOnlyThatNode_WithLocatedNodeErrors_AndNeverAppliesForce()
        {
            var cases = new (string Name, ActNode Node, bool Is2D, bool AddBody, bool Disable, string ExpectedMessage)[]
            {
                ("missing-3d", Force3D("n"), false, false, false, "缺少 Rigidbody"),
                ("kinematic-3d", Force3D("n"), false, true, true, "Rigidbody 已禁用"),
                ("bad-combo-3d", Force3D("n", mode: ActForceApplyMode.Instant, forceMode: ForceMode.Force), false, true, false, "组合非法"),
                ("nan-force-3d", Force3D("n", force: new Vector3(float.NaN, 0f, 0f)), false, true, false, "force 含非法数值"),
                ("bad-point-3d", Force3D("n", usePoint: true, point: new Vector3(0f, float.NaN, 0f)), false, true, false, "point 含非法数值"),
                ("missing-2d", Force2D("n"), true, false, false, "缺少 Rigidbody2D"),
                ("disabled-2d", Force2D("n"), true, true, true, "Rigidbody2D 已禁用"),
                ("bad-combo-2d", Force2D("n", mode: ActForceApplyMode.Continuous, forceMode: ActForceMode2D.Impulse), true, true, false, "组合非法")
            };

            foreach (var testCase in cases)
            {
                var map = new GameObject("Act09_PlayGate_" + testCase.Name);
                try
                {
                    if (testCase.AddBody)
                    {
                        if (testCase.Is2D)
                        {
                            var body2D = map.AddComponent<Rigidbody2D>();
                            body2D.gravityScale = 0f;
                            if (testCase.Disable)
                            {
                                body2D.simulated = false;
                            }
                        }
                        else
                        {
                            var body = map.AddComponent<Rigidbody>();
                            body.useGravity = false;
                            if (testCase.Disable)
                            {
                                body.isKinematic = true;
                            }
                        }
                    }

                    var runner = map.AddComponent<ActRunner>();
                    runner.AutoUpdate = false;
                    var failed = 0;
                    var started = 0;
                    runner.Failed += _ => failed++;
                    runner.Started += _ => started++;
                    var asset = AssetWith(testCase.Node);
                    try
                    {
                        Assert.That(runner.Play(asset), Is.True,
                            testCase.Name + "：节点局部 Error 只禁用该节点，其余空时间线照常开始：" + DescribeProblems(runner.Problems));
                        Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing), testCase.Name);
                        Assert.That(failed, Is.Zero, testCase.Name + "：节点局部 Error 不触发 Failed。");
                        Assert.That(started, Is.EqualTo(1), testCase.Name + " 照常进入 Playing。");
                        Assert.That(runner.LastError, Is.Null, testCase.Name);
                        Assert.That(runner.Problems.Any(p => p.BlocksPlayback), Is.False, testCase.Name);
                        var errors = Errors(runner.Problems);
                        Assert.That(errors.Count, Is.EqualTo(1), testCase.Name + ": " + DescribeProblems(runner.Problems));
                        Assert.That(errors[0].Scope, Is.EqualTo(ActProblemScope.Node), testCase.Name);
                        Assert.That(errors[0].BlocksPlayback, Is.False, testCase.Name);
                        Assert.That(errors[0].TrackIndex, Is.EqualTo(0), testCase.Name);
                        Assert.That(errors[0].NodeIndex, Is.EqualTo(0), testCase.Name);
                        Assert.That(errors[0].NodeId, Is.EqualTo("n"), testCase.Name);
                        Assert.That(errors[0].Message, Does.Contain(testCase.ExpectedMessage), testCase.Name);
                        Assert.That(runner.CurrentTime, Is.Zero, testCase.Name);

                        // The disabled node never enters / never applies force: no fixed-step calls at all.
                        runner.Tick(0f);
                        runner.PhysicsStep(0.02f);
                        Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero, testCase.Name);
                        Assert.That(ActRigidbody2DForceNode.DiagnosticFixedStepCalls, Is.Zero, testCase.Name);
                        Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing), testCase.Name);

                        // The empty (all-disabled) timeline still completes at its Duration.
                        runner.Tick(1f);
                        Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle), testCase.Name);
                        Assert.That(failed, Is.Zero, testCase.Name);
                        Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero, testCase.Name);
                        Assert.That(ActRigidbody2DForceNode.DiagnosticFixedStepCalls, Is.Zero, testCase.Name);
                    }
                    finally
                    {
                        runner.Dispose();
                        UnityEngine.Object.DestroyImmediate(asset);
                    }
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(map);
                }
            }
        }

        [Test]
        public void Play_ZeroForceWarning_DoesNotBlockPlayback_BothNodes()
        {
            // 3D：零向量 Warning 不阻塞；物理步在 EditMode 下不施力；自然播完。
            var completed3D = 0;
            _runner3D.Completed += _ => completed3D++;
            Add3D(_asset3D, Force3D("zero-3d", force: Vector3.zero));
            Assert.That(_runner3D.Play(_asset3D), Is.True, DescribeProblems(_runner3D.Problems));
            Assert.That(_runner3D.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Errors(_runner3D.Problems), Is.Empty, DescribeProblems(_runner3D.Problems));
            Assert.That(Warnings(_runner3D.Problems).Count, Is.EqualTo(1), DescribeProblems(_runner3D.Problems));
            _runner3D.Tick(0f);
            Assert.That(_runner3D.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(_runner3D.PhysicsStep(0.02f), Is.True, "Warning 不阻塞物理步调度。");
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.Zero, "EditMode 下不施力。");
            _runner3D.Tick(1.5f);
            Assert.That(completed3D, Is.EqualTo(1), "自然播完触发 Completed 一次。");
            Assert.That(_runner3D.State, Is.EqualTo(ActRunnerState.Idle));

            // 2D：同样只 Warning，不阻塞（独立 2D 目标 + 独立 Runner）。
            var completed2D = 0;
            _runner2D.Completed += _ => completed2D++;
            var asset2D = AssetWith(Force2D("zero-2d", force: Vector3.zero));
            try
            {
                Assert.That(_runner2D.Play(asset2D), Is.True, DescribeProblems(_runner2D.Problems));
                Assert.That(_runner2D.State, Is.EqualTo(ActRunnerState.Playing));
                Assert.That(Errors(_runner2D.Problems), Is.Empty, DescribeProblems(_runner2D.Problems));
                Assert.That(Warnings(_runner2D.Problems).Count, Is.EqualTo(1), DescribeProblems(_runner2D.Problems));
                _runner2D.Tick(0f);
                Assert.That(_runner2D.PhysicsStep(0.02f), Is.True, "2D Warning 不阻塞物理步调度。");
                Assert.That(ActRigidbody2DForceNode.DiagnosticContinuousApplications, Is.Zero, "EditMode 下不施力。");
                _runner2D.Tick(1.5f);
                Assert.That(completed2D, Is.EqualTo(1), "2D 自然播完触发 Completed 一次。");
                Assert.That(_runner2D.State, Is.EqualTo(ActRunnerState.Idle));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset2D);
            }
        }

        // ---------------------------------------------------------------- EditMode 门控 / 内核物理步

        [Test]
        public void EditMode_PhysicsStep_ReachesHooks_ButNeverAppliesForce_OrMovesBodies()
        {
            // --- 3D
            _body3D.linearVelocity = Vector3.zero;
            Add3D(_asset3D, Force3D("cont-3d", 0f, 1f, mode: ActForceApplyMode.Continuous, forceMode: ForceMode.Force,
                force: new Vector3(20f, 0f, 0f)));
            Add3D(_asset3D, Force3D("inst-3d", 0f, 1f, mode: ActForceApplyMode.Instant, forceMode: ForceMode.Impulse,
                force: new Vector3(0f, 6f, 0f), usePoint: true, point: new Vector3(1f, 2f, 3f)));
            Assert.That(_runner3D.Play(_asset3D), Is.True, DescribeProblems(_runner3D.Problems));
            Assert.That(_runner3D.State, Is.EqualTo(ActRunnerState.Playing));
            _runner3D.Tick(0f);
            Assert.That(_runner3D.CurrentTime, Is.Zero);
            for (var step = 0; step < 5; step++)
            {
                Assert.That(_runner3D.PhysicsStep(0.02f), Is.True);
            }

            Assert.That(_runner3D.CurrentTime, Is.Zero, "PhysicsStep 不推进主时间轴。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(10), "3D 两个活跃节点各收到 5 次物理步钩子。");
            Assert.That(ActRigidbodyForceNode.DiagnosticEditModeSkips, Is.EqualTo(10));
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.Zero, "EditMode 绝不调用 AddForce。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero, "EditMode 绝不调用 AddForce。");
            Assert.That(ActRigidbodyForceNode.DiagnosticCenterApplications, Is.Zero);
            Assert.That(ActRigidbodyForceNode.DiagnosticPointApplications, Is.Zero);
            Assert.That(Application.isPlaying, Is.False);
            Assert.That(_body3D.linearVelocity, Is.EqualTo(Vector3.zero), "EditMode 下刚体速度不得被改变。");
            Assert.That(_body3D.angularVelocity, Is.EqualTo(Vector3.zero));
            Assert.That(_body3D.position, Is.EqualTo(Vector3.zero));
            _runner3D.Tick(1.5f);
            Assert.That(_runner3D.State, Is.EqualTo(ActRunnerState.Idle));

            // --- 2D（独立 2D 目标 + 独立 Runner）
            _body2D.linearVelocity = Vector2.zero;
            var asset2D = AssetWith(
                Force2D("cont-2d", 0f, 1f, mode: ActForceApplyMode.Continuous, forceMode: ActForceMode2D.Force,
                    force: new Vector3(20f, 0f, 0f)),
                Force2D("inst-2d", 0f, 1f, mode: ActForceApplyMode.Instant, forceMode: ActForceMode2D.Impulse,
                    force: new Vector3(0f, 6f, 0f), usePoint: true, point: new Vector3(1f, 2f, 0f)));
            try
            {
                Assert.That(_runner2D.Play(asset2D), Is.True, DescribeProblems(_runner2D.Problems));
                Assert.That(_runner2D.State, Is.EqualTo(ActRunnerState.Playing));
                _runner2D.Tick(0f);
                for (var step = 0; step < 5; step++)
                {
                    Assert.That(_runner2D.PhysicsStep(0.02f), Is.True);
                }

                Assert.That(_runner2D.CurrentTime, Is.Zero);
                Assert.That(ActRigidbody2DForceNode.DiagnosticFixedStepCalls, Is.EqualTo(10));
                Assert.That(ActRigidbody2DForceNode.DiagnosticEditModeSkips, Is.EqualTo(10));
                Assert.That(ActRigidbody2DForceNode.DiagnosticContinuousApplications, Is.Zero);
                Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero);
                Assert.That(ActRigidbody2DForceNode.DiagnosticCenterApplications, Is.Zero);
                Assert.That(ActRigidbody2DForceNode.DiagnosticPointApplications, Is.Zero);
                Assert.That(_body2D.linearVelocity, Is.EqualTo(Vector2.zero), "EditMode 下 2D 刚体速度不得被改变。");
                Assert.That(_body2D.angularVelocity, Is.EqualTo(0f));
                Assert.That(_body2D.position, Is.EqualTo(Vector2.zero));
                _runner2D.Tick(1.5f);
                Assert.That(_runner2D.State, Is.EqualTo(ActRunnerState.Idle));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset2D);
            }
        }

        [Test]
        public void Kernel_PhysicsStep_OnlyCallsActiveNodes_EvenInEditMode()
        {
            Add3D(_asset3D, Force3D("late", 0.5f, 1f, mode: ActForceApplyMode.Continuous, forceMode: ForceMode.Force,
                force: new Vector3(5f, 0f, 0f)));
            var playback = ActPlayback.Compile(_asset3D, _target3D, null, null);
            try
            {
                Assert.That(playback.HasErrors, Is.False, DescribeProblems(playback));
                Assert.That(playback.Prepare(null), Is.True);
                playback.PhysicsStep(0.02f);
                Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero, "未进入区间：不调用钩子。");

                playback.Advance(0.5f);
                Assert.That(playback.ActiveCount, Is.EqualTo(1));
                playback.PhysicsStep(0.02f);
                Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(1));
                Assert.That(ActRigidbodyForceNode.DiagnosticEditModeSkips, Is.EqualTo(1));
                Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.Zero, "EditMode 下即使活跃也不施力。");

                playback.Advance(1.0f); // 离开 [0.5, 1.5)
                Assert.That(playback.ActiveCount, Is.Zero);
                playback.PhysicsStep(0.02f);
                playback.PhysicsStep(0.02f);
                Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(1), "离开区间后新物理步不再调用钩子。");
                Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.Zero);
            }
            finally
            {
                playback.Dispose();
            }
        }

        [Test]
        public void Kernel_PhysicsStep_NonPositiveDelta_AndPauseGate_DoNotRunHooks()
        {
            Add3D(_asset3D, Force3D("cont", 0f, 1f));
            Assert.That(_runner3D.Play(_asset3D), Is.True, DescribeProblems(_runner3D.Problems));
            _runner3D.Tick(0f);
            Assert.That(_runner3D.PhysicsStep(0f), Is.True, "dt=0 是合法调用，但内核忽略。");
            Assert.That(_runner3D.PhysicsStep(-1f), Is.True);
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero, "非正物理步长不调用钩子。");

            Assert.That(_runner3D.PhysicsStep(0.02f), Is.True);
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(1));
            _runner3D.Pause();
            Assert.That(_runner3D.PhysicsStep(0.02f), Is.False, "Paused：API 拒绝物理步。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(1), "Paused：不调用钩子。");
            _runner3D.Resume();
            Assert.That(_runner3D.PhysicsStep(0.02f), Is.True);
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(2));
            _runner3D.Stop();
            Assert.That(_runner3D.PhysicsStep(0.02f), Is.False);
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(2));
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.Zero);
        }

        [Test]
        public void Kernel_PhysicsStep_NodePausesOrStopsMidStep_RemainingForceNodesDoNotRunInThatStep()
        {
            // 同一物理步内：排在前面的节点把 Runner 暂停 → 后面的受力节点本步不得施力。
            Add3D(_asset3D, new FixedStepGateProbeNode { id = "gate-pause", start = 0f, length = 1f, pause = true });
            Add3D(_asset3D, Force3D("cont-pause", 0f, 1f, mode: ActForceApplyMode.Continuous, forceMode: ForceMode.Force,
                force: new Vector3(10f, 0f, 0f)));
            Assert.That(_runner3D.Play(_asset3D), Is.True, DescribeProblems(_runner3D.Problems));
            _runner3D.Tick(0f);
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero);

            Assert.That(_runner3D.PhysicsStep(0.02f), Is.True);
            Assert.That(_runner3D.State, Is.EqualTo(ActRunnerState.Paused), "排在前面的节点在本步内暂停了 Runner。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero,
                "本步内被暂停后，后面的受力节点不得再收到固定步钩子/施力。");
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.Zero);

            _runner3D.Resume();
            Assert.That(_runner3D.PhysicsStep(0.02f), Is.True);
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(1), "恢复后的下一步照常到达受力节点（EditMode 仅跳过施力）。");
            Assert.That(ActRigidbodyForceNode.DiagnosticEditModeSkips, Is.EqualTo(1));
            _runner3D.Stop();

            // 停止场景：前面的节点在本步内 Stop → 后面的受力节点本步不得施力；之后也没有任何物理步。
            ActRigidbodyForceNode.ResetDiagnostics();
            var target = NewGameObject("Act09_MidStepStopTarget");
            var body = target.AddComponent<Rigidbody>();
            body.useGravity = false;
            var runner = target.AddComponent<ActRunner>();
            runner.AutoUpdate = false;
            var asset = AssetWith(
                new FixedStepGateProbeNode { id = "gate-stop", start = 0f, length = 1f, stop = true },
                Force3D("cont-stop", 0f, 1f, mode: ActForceApplyMode.Instant, forceMode: ForceMode.Impulse,
                    force: new Vector3(0f, 5f, 0f)));
            try
            {
                Assert.That(runner.Play(asset), Is.True, DescribeProblems(runner.Problems));
                runner.Tick(0f);
                Assert.That(runner.PhysicsStep(0.02f), Is.False,
                    "排在前面的节点在本步内 Stop 使会话结束，PhysicsStep 返回 false（会话已不在 Playing）。");
                Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle), "排在前面的节点在本步内 Stop 了 Runner。");
                Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero,
                    "本步内被 Stop 后，后面的受力节点不得再收到固定步钩子/施力。");
                Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero);
                Assert.That(runner.PhysicsStep(0.02f), Is.False, "Stop 后物理步入口被拒绝。");
                Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero);
            }
            finally
            {
                runner.Dispose();
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }
    }

    /// <summary>
    /// 测试专用探针节点：在固定物理步钩子内暂停或停止所属 ActRunner，用来验证“同一个物理步内被 Pause/Stop 后
    /// 剩余受力节点不再施力”。不带 [ActNode]，不进入节点库/注册表。
    /// </summary>
    [Serializable]
    public sealed class FixedStepGateProbeNode : ActNode
    {
        public bool pause;
        public bool stop;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            return new GateRuntime(context == null ? null : context.Runner, pause, stop);
        }

        private sealed class GateRuntime : ActNodeRuntime
        {
            private readonly ActRunner _runner;
            private readonly bool _pause;
            private readonly bool _stop;
            private bool _triggered;

            public GateRuntime(ActRunner runner, bool pause, bool stop)
            {
                _runner = runner;
                _pause = pause;
                _stop = stop;
            }

            public override void OnFixedStep(float fixedDeltaTime)
            {
                if (_triggered || _runner == null)
                {
                    return;
                }

                _triggered = true;
                if (_stop)
                {
                    _runner.Stop();
                }
                else if (_pause)
                {
                    _runner.Pause();
                }
            }
        }
    }
}
