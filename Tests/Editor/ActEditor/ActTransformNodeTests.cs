using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 06 Transform 节点接缝（EditMode）：
    ///  - 发现/默认值；校验（枚举、曲线、非有限向量、World Scale 不支持、无目标结构校验、同空间同通道重叠冲突与定位、
    ///    端点相邻允许、不同通道/不同空间可并行、同轨重叠并存、非 Transform 节点不参与）；
    ///  - 求值：Position/Euler Rotation/Scale × Local/World（可验证的）起值、曲线中点、终值、半开边界、u=1 先结算再退出；
    ///    Restore 精确回原值、Keep 留终值；首次进入前原值捕获；再播放 / Loop 回基准；Seek 与正向推进一致；
    ///    时间轴拉伸不作用 Transform、Speed 只缩放时间；会话隔离与节点数据不被修改。
    /// </summary>
    public class ActTransformNodeTests : ActRuntimeTestBase
    {
        private const string ConflictPrefix = "变换通道冲突";

        private ActAsset _asset;
        private Transform _transform;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
            _transform = Target.transform;
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            _transform.localRotation = Quaternion.identity;
            _transform.localScale = new Vector3(2f, 3f, 4f);
        }

        [TearDown]
        public void TearDown()
        {
            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }
        }

        // ---------------------------------------------------------------- 辅助

        private static ActTransformNode MakeNode(
            string id,
            ActTransformChannel channel,
            ActTransformSpace space,
            Vector3 from,
            Vector3 to,
            float start,
            float length,
            AnimationCurve curve = null,
            ActTransformEndBehavior end = ActTransformEndBehavior.Restore)
        {
            return new ActTransformNode
            {
                id = id,
                channel = channel,
                space = space,
                fromValue = from,
                toValue = to,
                start = start,
                length = length,
                curve = curve ?? AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = end
            };
        }

        private ActTrack Track(params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(_asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            _asset.tracks.Add(track);
            return track;
        }

        private void PlayRunner()
        {
            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
        }

        private ActPlayback StartPlayback()
        {
            return CompilePrepared(_asset, null, Runner);
        }

        private static string DescribeProblems(IEnumerable<ActProblem> problems)
        {
            return string.Join(" | ", problems.Select(p =>
                (p.IsError ? "Error" : "Warning") + " T" + p.TrackIndex + " N" + p.NodeIndex + " [" + p.NodeId + "]: " +
                p.Message));
        }

        private static List<ActProblem> Errors(ActAsset asset, GameObject target = null)
        {
            return ActValidator.Validate(asset, target).Where(p => p.IsError).ToList();
        }

        private static void AssertVector(Vector3 actual, Vector3 expected, float tolerance = 1e-4f, string context = null)
        {
            var prefix = string.IsNullOrEmpty(context) ? string.Empty : context + ": ";
            Assert.That(actual.x, Is.EqualTo(expected.x).Within(tolerance), prefix + "x (actual " + actual + ", expected " + expected + ")");
            Assert.That(actual.y, Is.EqualTo(expected.y).Within(tolerance), prefix + "y (actual " + actual + ", expected " + expected + ")");
            Assert.That(actual.z, Is.EqualTo(expected.z).Within(tolerance), prefix + "z (actual " + actual + ", expected " + expected + ")");
        }

        private static void AssertVectorExact(Vector3 actual, Vector3 expected, string context = null)
        {
            var prefix = string.IsNullOrEmpty(context) ? string.Empty : context + ": ";
            Assert.That(actual.x, Is.EqualTo(expected.x), prefix + "x (actual " + actual + ", expected " + expected + ")");
            Assert.That(actual.y, Is.EqualTo(expected.y), prefix + "y (actual " + actual + ", expected " + expected + ")");
            Assert.That(actual.z, Is.EqualTo(expected.z), prefix + "z (actual " + actual + ", expected " + expected + ")");
        }

        private static void AssertEuler(Vector3 actual, Vector3 expected, float tolerance = 1e-2f, string context = null)
        {
            var prefix = string.IsNullOrEmpty(context) ? string.Empty : context + ": ";
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(actual.x, expected.x)), Is.LessThanOrEqualTo(tolerance),
                prefix + "x (actual " + actual + ", expected " + expected + ")");
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(actual.y, expected.y)), Is.LessThanOrEqualTo(tolerance),
                prefix + "y (actual " + actual + ", expected " + expected + ")");
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(actual.z, expected.z)), Is.LessThanOrEqualTo(tolerance),
                prefix + "z (actual " + actual + ", expected " + expected + ")");
        }

        private static void AssertRotation(Quaternion actual, Quaternion expected, float toleranceDegrees = 0.05f, string context = null)
        {
            Assert.That(Quaternion.Angle(actual, expected), Is.LessThanOrEqualTo(toleranceDegrees),
                (context ?? "rotation") + " (actual " + actual.eulerAngles + ", expected " + expected.eulerAngles + ")");
        }

        /// <summary>Build a curve through AddKey (the AnimationCurve ctor silently drops NaN keys; AddKey preserves them).</summary>
        private static AnimationCurve CurveWithKey(float time, float value)
        {
            var curve = new AnimationCurve();
            curve.AddKey(new Keyframe(0f, 0f));
            curve.AddKey(new Keyframe(time, value));
            curve.AddKey(new Keyframe(1f, 1f));
            return curve;
        }

        // ---------------------------------------------------------------- 发现与默认值

        [Test]
        public void Discovery_IsBuiltInTransformNode_WithSpecDefaults()
        {
            var descriptor = ActNodeRegistry.Find(typeof(ActTransformNode));
            Assert.That(descriptor, Is.Not.Null, "Transform 节点必须被节点库自动发现。");
            Assert.That(descriptor.Category, Is.EqualTo("变换"));
            Assert.That(descriptor.DisplayName, Is.EqualTo("Transform"));
            Assert.That(descriptor.PlayModeOnly, Is.False, "Transform 节点在 EditMode 预览中可执行。");
            Assert.That(ActNodeRegistry.Categories, Does.Contain("变换"));
            Assert.That(ActNodeRegistry.Search("变换", "transform").Select(d => d.NodeType), Does.Contain(typeof(ActTransformNode)));
            Assert.That(ActNodeRegistry.Search(null, "TRANSFORM").Select(d => d.NodeType), Does.Contain(typeof(ActTransformNode)));
            Assert.That(ActNodeRegistry.Search("变换", "位置").Select(d => d.NodeType), Does.Contain(typeof(ActTransformNode)));

            var created = descriptor.CreateNode();
            Assert.That(created, Is.TypeOf<ActTransformNode>());
            var node = (ActTransformNode)created;
            Assert.That(node.id, Is.Not.Null.And.Not.Empty);
            Assert.That(node.start, Is.EqualTo(0f));
            Assert.That(node.length, Is.EqualTo(ActNode.DefaultLength));
            Assert.That(node.channel, Is.EqualTo(ActTransformChannel.Position));
            Assert.That(node.space, Is.EqualTo(ActTransformSpace.Local));
            Assert.That(node.fromValue, Is.EqualTo(Vector3.zero));
            Assert.That(node.toValue, Is.EqualTo(Vector3.zero));
            Assert.That(node.endBehavior, Is.EqualTo(ActTransformEndBehavior.Restore));
            Assert.That(node.curve, Is.Not.Null);
            Assert.That(node.curve.length, Is.EqualTo(2), "默认曲线为线性两点。");
            Assert.That(node.curve.keys[0].time, Is.EqualTo(0f));
            Assert.That(node.curve.keys[0].value, Is.EqualTo(0f));
            Assert.That(node.curve.keys[1].time, Is.EqualTo(1f));
            Assert.That(node.curve.keys[1].value, Is.EqualTo(1f));
            Assert.That(node.curve.Evaluate(0.25f), Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(node.curve.Evaluate(0.75f), Is.EqualTo(0.75f).Within(1e-5f));
        }

        // ---------------------------------------------------------------- 校验

        [Test]
        public void Validate_ValidSupportedChannels_PassWithAndWithoutTarget()
        {
            Track(MakeNode("local-position", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, new Vector3(1, 2, 3), 0f, 2f));
            Track(MakeNode("world-position", ActTransformChannel.Position, ActTransformSpace.World, Vector3.zero, new Vector3(1, 2, 3), 0f, 2f));
            Track(MakeNode("local-euler", ActTransformChannel.EulerRotation, ActTransformSpace.Local, Vector3.zero, new Vector3(0, 90, 0), 0f, 2f));
            Track(MakeNode("world-euler", ActTransformChannel.EulerRotation, ActTransformSpace.World, Vector3.zero, new Vector3(0, 90, 0), 0f, 2f));
            Track(MakeNode("local-scale", ActTransformChannel.Scale, ActTransformSpace.Local, new Vector3(1, 1, 1), new Vector3(2, 2, 2), 0f, 2f));

            Assert.That(Errors(_asset, Target), Is.Empty, "All five supported (channel, space) combinations are valid even in parallel.");
            Assert.That(ActValidator.Validate(_asset, null).Where(p => p.IsError), Is.Empty,
                "Structural validation without a target must accept valid Transform nodes.");
            Assert.That(Errors(_asset, Target), Is.Empty, "A target always has a Transform; no target-binding error is expected.");
        }

        [Test]
        public void Validate_WorldScale_IsLocatedError_AndPlayIsRejectedWithoutWriting()
        {
            _transform.localScale = new Vector3(2f, 3f, 4f);
            var node = MakeNode("world-scale", ActTransformChannel.Scale, ActTransformSpace.World, new Vector3(1, 1, 1),
                new Vector3(5, 5, 5), 0f, 1f);
            Track(node);

            var errors = Errors(_asset, Target);
            Assert.That(errors.Any(p => p.NodeId == "world-scale" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                         p.Message.Contains("世界") && p.Message.Contains("Scale") && p.Message.Contains("不支持")),
                Is.True, "World Scale must be an explicit located Error: " + DescribeProblems(errors));
            Assert.That(errors.Any(p => p.Message.StartsWith(ConflictPrefix)), Is.False,
                "Unsupported World Scale is not a channel conflict: " + DescribeProblems(errors));
            Assert.That(ActValidator.Validate(_asset, null).Any(p => p.IsError && p.NodeId == "world-scale"),
                Is.True, "World Scale is structurally invalid, independent of a target.");

            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "World Scale 是节点局部 Error：只禁用该节点。");
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                p.NodeId == "world-scale" && p.Message.Contains("世界")), Is.True,
                DescribeProblems(Runner.Problems));
            Runner.Tick(0.5f);
            Runner.Tick(2f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "被禁用的 World Scale 节点不写通道；时间线按 Duration 走完。");
            AssertVectorExact(_transform.localScale, new Vector3(2f, 3f, 4f), "Disabled World Scale node must not write any transform channel.");
            Runner.Stop();
            AssertVectorExact(_transform.localScale, new Vector3(2f, 3f, 4f), "No silent localScale fallback for World Scale.");

            // The same node in Local space is supported and writes localScale.
            node.space = ActTransformSpace.Local;
            Assert.That(Errors(_asset, Target), Is.Empty, DescribeProblems(ActValidator.Validate(_asset, Target)));
            PlayRunner();
            Runner.Tick(0.5f);
            AssertVector(_transform.localScale, new Vector3(3f, 3f, 3f), 1e-4f, "Local Scale at u=0.5");
            Runner.Stop();
            AssertVectorExact(_transform.localScale, new Vector3(2f, 3f, 4f), "Local Scale Restore");
        }

        [Test]
        public void Validate_InvalidEnums_Curve_AndNonFiniteVectors_AreLocatedErrors()
        {
            // Valid extremes: y overshoot and non-zero y(0) are allowed; negative from/to components are fine.
            Track(MakeNode("ok", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(-1, -2, -3),
                new Vector3(4, 5, 6), 0f, 1f,
                curve: new AnimationCurve(new Keyframe(0f, 0.25f), new Keyframe(0.5f, 1.8f), new Keyframe(1f, 1f))));
            Assert.That(Errors(_asset, Target), Is.Empty, DescribeProblems(ActValidator.Validate(_asset, Target)));

            var cases = new List<(string name, Action<ActTransformNode> mutate, string[] tokens)>
            {
                ("bad-channel", n => n.channel = (ActTransformChannel)99, new[] { "通道" }),
                ("bad-space", n => n.space = (ActTransformSpace)99, new[] { "空间" }),
                ("bad-end", n => n.endBehavior = (ActTransformEndBehavior)99, new[] { "结束行为" }),
                ("null-curve", n => n.curve = null, new[] { "曲线" }),
                ("empty-curve", n => n.curve = new AnimationCurve(), new[] { "曲线" }),
                ("x-above-one", n => n.curve = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(1.5f, 1f)), new[] { "曲线", "0..1" }),
                ("x-below-zero", n => n.curve = new AnimationCurve(new Keyframe(-0.25f, 0f), new Keyframe(1f, 1f)), new[] { "0..1" }),
                ("not-increasing", n => n.curve = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.5f, 0.5f), new Keyframe(0.5f, 0.75f), new Keyframe(1f, 1f)), new[] { "递增" }),
                ("y-nan", n => n.curve = CurveWithKey(0.5f, float.NaN), new[] { "y", "有限" }),
                ("y-infinity", n => n.curve = CurveWithKey(1f, float.PositiveInfinity), new[] { "y", "有限" }),
                ("from-nan", n => n.fromValue = new Vector3(float.NaN, 0f, 0f), new[] { "起值" }),
                ("from-infinity", n => n.fromValue = new Vector3(0f, 0f, float.NegativeInfinity), new[] { "起值" }),
                ("to-nan", n => n.toValue = new Vector3(0f, float.NaN, 0f), new[] { "终值" }),
                ("to-infinity", n => n.toValue = new Vector3(float.PositiveInfinity, 0f, 0f), new[] { "终值" })
            };

            foreach (var testCase in cases)
            {
                _asset.tracks.Clear();
                var node = MakeNode("case-" + testCase.name, ActTransformChannel.Position, ActTransformSpace.Local,
                    Vector3.zero, Vector3.one, 0f, 1f);
                testCase.mutate(node);
                Track(node);
                var problems = ActValidator.Validate(_asset, Target);
                var errors = problems.Where(p => p.IsError).ToList();
                Assert.That(errors, Is.Not.Empty, "Expected a located Error for case " + testCase.name);
                Assert.That(errors.Any(p => p.NodeId == "case-" + testCase.name && p.TrackIndex == 0 && p.NodeIndex == 0),
                    Is.True, "Error must carry nodeId/track/node location for " + testCase.name + ": " + DescribeProblems(problems));
                foreach (var token in testCase.tokens)
                {
                    Assert.That(errors.Any(p => p.Message.Contains(token)), Is.True,
                        "Error for " + testCase.name + " should mention '" + token + "': " + DescribeProblems(problems));
                }
            }
        }

        [Test]
        public void Validate_ChannelConflict_SameSpaceSameChannelAcrossTracks_ReportsBothLocatedErrors()
        {
            var cases = new (float aStart, float aLen, float bStart, float bLen, string label)[]
            {
                (0f, 2f, 1f, 2f, "partial overlap"),
                (0f, 2f, 0f, 2f, "identical interval"),
                (0f, 4f, 1f, 1f, "containment"),
                (1f, 1f, 0f, 3f, "containment reversed")
            };

            foreach (var testCase in cases)
            {
                _asset.tracks.Clear();
                Track(MakeNode("a", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, Vector3.one,
                    testCase.aStart, testCase.aLen));
                Track(MakeNode("b", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, Vector3.one,
                    testCase.bStart, testCase.bLen));

                var problems = ActValidator.Validate(_asset, Target);
                var errors = problems.Where(p => p.IsError).ToList();
                var conflictA = errors.Where(p => p.NodeId == "a" && p.Message.StartsWith(ConflictPrefix)).ToList();
                var conflictB = errors.Where(p => p.NodeId == "b" && p.Message.StartsWith(ConflictPrefix)).ToList();

                Assert.That(conflictA, Is.Not.Empty, "Node A must get a located channel-conflict Error (" + testCase.label + "): " + DescribeProblems(problems));
                Assert.That(conflictB, Is.Not.Empty, "Node B must get a located channel-conflict Error (" + testCase.label + "): " + DescribeProblems(problems));
                Assert.That(conflictA.Any(p => p.TrackIndex == 0 && p.NodeIndex == 0 && p.Message.Contains("轨道 2") &&
                                              p.Message.Contains("第 1 个节点") && p.Message.Contains("Local") && p.Message.Contains("Position") &&
                                              p.Message.Contains("重叠")),
                    Is.True, "A's Error must locate B and name space/channel (" + testCase.label + "): " + DescribeProblems(problems));
                Assert.That(conflictB.Any(p => p.TrackIndex == 1 && p.NodeIndex == 0 && p.Message.Contains("轨道 1") &&
                                              p.Message.Contains("第 1 个节点") && p.Message.Contains("Local") && p.Message.Contains("Position") &&
                                              p.Message.Contains("重叠")),
                    Is.True, "B's Error must locate A and name space/channel (" + testCase.label + "): " + DescribeProblems(problems));
            }
        }

        [Test]
        public void Validate_EndpointAdjacent_SameChannel_IsAllowed()
        {
            // Cross-track, half-open intervals: [0,2) and [2,3) are adjacent, not overlapping.
            Track(MakeNode("a", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, Vector3.one, 0f, 2f));
            Track(MakeNode("b", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, Vector3.one, 2f, 1f));
            Assert.That(Errors(_asset, Target), Is.Empty, DescribeProblems(ActValidator.Validate(_asset, Target)));

            // Same track adjacent: both the generic same-track overlap and the Transform channel rule allow it.
            _asset.tracks.Clear();
            Track(MakeNode("c", ActTransformChannel.EulerRotation, ActTransformSpace.Local, Vector3.zero, Vector3.one, 0f, 2f),
                MakeNode("d", ActTransformChannel.EulerRotation, ActTransformSpace.Local, Vector3.zero, Vector3.one, 2f, 1f));
            Assert.That(Errors(_asset, Target), Is.Empty, DescribeProblems(ActValidator.Validate(_asset, Target)));

            // A gap is also fine.
            _asset.tracks.Clear();
            Track(MakeNode("e", ActTransformChannel.Scale, ActTransformSpace.Local, Vector3.one, Vector3.one, 0f, 1f));
            Track(MakeNode("f", ActTransformChannel.Scale, ActTransformSpace.Local, Vector3.one, Vector3.one, 1.5f, 1f));
            Assert.That(Errors(_asset, Target), Is.Empty, DescribeProblems(ActValidator.Validate(_asset, Target)));
        }

        [Test]
        public void Validate_DifferentChannelsAndSpaces_CanRunInParallel()
        {
            // Same space, different channels.
            Track(MakeNode("p", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, Vector3.one, 0f, 2f));
            Track(MakeNode("r", ActTransformChannel.EulerRotation, ActTransformSpace.Local, Vector3.zero, Vector3.one, 0f, 2f));
            Track(MakeNode("s", ActTransformChannel.Scale, ActTransformSpace.Local, Vector3.one, Vector3.one, 0f, 2f));
            // Same channel, different spaces.
            Track(MakeNode("wp", ActTransformChannel.Position, ActTransformSpace.World, Vector3.zero, Vector3.one, 0f, 2f));
            Track(MakeNode("wr", ActTransformChannel.EulerRotation, ActTransformSpace.World, Vector3.zero, Vector3.one, 0f, 2f));

            Assert.That(Errors(_asset, Target), Is.Empty,
                "Different channels or different spaces are independent channels and may overlap: " +
                DescribeProblems(ActValidator.Validate(_asset, Target)));
            Assert.That(ActValidator.Validate(_asset, Target).Any(p => p.Message.StartsWith(ConflictPrefix)), Is.False);
        }

        [Test]
        public void Validate_SameTrackOverlap_CoexistsWithTransformChannelConflict()
        {
            // Same track, same channel: generic same-track overlap AND Transform channel conflict both report.
            Track(
                MakeNode("a", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, Vector3.one, 0f, 2f),
                MakeNode("b", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, Vector3.one, 1f, 2f));
            var errors = Errors(_asset, Target);
            foreach (var id in new[] { "a", "b" })
            {
                Assert.That(errors.Any(p => p.NodeId == id && p.Message.Contains("同轨道") && p.Message.Contains("重叠")), Is.True,
                    "Generic same-track overlap must still be reported for " + id + ": " + DescribeProblems(errors));
                Assert.That(errors.Any(p => p.NodeId == id && p.Message.StartsWith(ConflictPrefix)), Is.True,
                    "Transform channel conflict must coexist for " + id + ": " + DescribeProblems(errors));
            }

            // Same track, different channels: only the generic same-track overlap applies.
            _asset.tracks.Clear();
            Track(
                MakeNode("c", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, Vector3.one, 0f, 2f),
                MakeNode("d", ActTransformChannel.EulerRotation, ActTransformSpace.Local, Vector3.zero, Vector3.one, 1f, 2f));
            errors = Errors(_asset, Target);
            Assert.That(errors.Count(p => p.Message.Contains("同轨道") && p.Message.Contains("重叠")), Is.GreaterThanOrEqualTo(2));
            Assert.That(errors.Any(p => p.Message.StartsWith(ConflictPrefix)), Is.False,
                "Different channels on the same track must not report a Transform channel conflict: " + DescribeProblems(errors));
        }

        [Test]
        public void Validate_OtherNodeTypes_DoNotParticipateInTransformChannelConflict()
        {
            Track(MakeNode("t", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, Vector3.one, 0f, 2f));
            Track(new ActEventKeyNode { id = "evt", key = "go", trigger = ActEventTrigger.Both, start = 0f, length = 2f });
            Track(new ActNumericPropertyNode
            {
                id = "num",
                componentTypeName = typeof(ActNumericTestTarget).AssemblyQualifiedName,
                fieldName = "speed",
                fromValue = 0,
                toValue = 2,
                start = 0f,
                length = 2f
            });
            Target.AddComponent<ActNumericTestTarget>();

            var problems = ActValidator.Validate(_asset, Target);
            Assert.That(problems.Where(p => p.IsError), Is.Empty, DescribeProblems(problems));
            Assert.That(problems.Any(p => p.Message.StartsWith(ConflictPrefix)), Is.False);
        }

        [Test]
        public void Play_IsRejectedWhenChannelConflict_AndSucceedsAfterFix()
        {
            var a = MakeNode("a", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0, 0, 0),
                new Vector3(10, 0, 0), 0f, 2f);
            var b = MakeNode("b", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(20, 0, 0),
                new Vector3(40, 0, 0), 1f, 2f);
            Track(a);
            Track(b);

            Assert.That(Runner.Play(_asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "a" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                                 p.Message.StartsWith(ConflictPrefix)), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "b" && p.TrackIndex == 1 && p.NodeIndex == 0 &&
                                                 p.Message.StartsWith(ConflictPrefix)), Is.True, DescribeProblems(Runner.Problems));
            Runner.Tick(0.5f);
            AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f), "Rejected Play must not write the Transform.");
            Runner.Stop();

            // Move b to the endpoint of a: now allowed (adjacent half-open intervals).
            b.start = 2f;
            PlayRunner();
            Runner.Tick(1f);
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "A at u=0.5");
            Runner.Tick(1f); // t=2.0: A exits (Restore), B enters at u=0.
            AssertVector(_transform.localPosition, new Vector3(20f, 0f, 0f), 1e-4f, "At boundary t=2.0: B's u=0 value wins (half-open).");
            Runner.Tick(0.5f);
            AssertVector(_transform.localPosition, new Vector3(25f, 0f, 0f), 1e-4f, "B at u=0.25");
            Runner.Tick(1.5f); // t=4.0 end: B Restore -> session baseline.
            AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f), "After fixed adjacent sequence, baseline restored.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
        }

        [Test]
        public void CreateRuntime_WithoutTarget_ReportsErrorAndHooksAreInert()
        {
            var node = MakeNode("no-target", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero, Vector3.one,
                0f, 1f);
            var problems = new List<ActProblem>();
            var validation = new ActNodeValidationContext(null, 0, 0, node, problems);
            var context = new ActNodeCompileContext(validation, null, null);

            var runtime = node.CreateRuntime(context);
            Assert.That(runtime, Is.Not.Null);
            Assert.That(problems.Any(p => p.IsError && p.NodeId == "no-target" && p.Message.Contains("目标")), Is.True,
                DescribeProblems(problems));

            Assert.DoesNotThrow(() =>
            {
                runtime.OnEnter(0f);
                runtime.OnTick(0f, 0f);
                runtime.OnTick(1f, 1f);
                runtime.OnExit(1f);
                runtime.OnRoundReset();
                runtime.Dispose();
            });
        }

        // ---------------------------------------------------------------- 求值：Local Position

        [Test]
        public void Evaluate_LocalPosition_Linear_StartMidTerminal_HalfOpen_AndRestoreExact()
        {
            var baseline = new Vector3(1f, 2f, 3f);
            _transform.localPosition = baseline;
            Track(MakeNode("pos", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 20f, 30f), 1f, 2f));

            using (var playback = StartPlayback())
            {
                playback.Advance(0.999f);
                AssertVectorExact(_transform.localPosition, baseline, "Before start the baseline is untouched.");

                playback.Advance(0.001f); // t=1.0 enter -> u=0 -> from.
                AssertVector(_transform.localPosition, new Vector3(0f, 0f, 0f), 1e-5f, "Enter writes u=0 (from).");

                playback.Advance(0.5f); // t=1.5 -> u=0.25
                AssertVector(_transform.localPosition, new Vector3(2.5f, 5f, 7.5f), 1e-4f, "u=0.25");

                playback.Advance(0.5f); // t=2.0 -> u=0.5
                AssertVector(_transform.localPosition, new Vector3(5f, 10f, 15f), 1e-4f, "u=0.5");

                playback.Advance(0.9f); // t=2.9 -> u=0.95
                AssertVector(_transform.localPosition, new Vector3(9.5f, 19f, 28.5f), 1e-4f, "u=0.95");

                playback.Advance(0.1f); // t=3.0 end: half-open -> u=1 settles, Restore returns the exact baseline.
                AssertVectorExact(_transform.localPosition, baseline, "At end the Restore node is gone and the exact baseline is back.");

                playback.Advance(0.5f);
                AssertVectorExact(_transform.localPosition, baseline, "After end the baseline stays untouched.");
                Assert.That(playback.ActiveCount, Is.EqualTo(0));
            }
        }

        [Test]
        public void Evaluate_LocalPosition_Keep_LeavesTerminal_NaturalAndBigStep()
        {
            var baseline = new Vector3(1f, 2f, 3f);
            _transform.localPosition = baseline;
            Track(MakeNode("keep", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(4f, 4f, 4f),
                new Vector3(8f, 8f, 8f), 1f, 1f, end: ActTransformEndBehavior.Keep));

            using (var playback = StartPlayback())
            {
                playback.Advance(1f); // t=1.0 enter -> u=0
                AssertVector(_transform.localPosition, new Vector3(4f, 4f, 4f), 1e-5f, "Enter writes u=0 (from).");
                playback.Advance(0.5f); // t=1.5 -> u=0.5
                AssertVector(_transform.localPosition, new Vector3(6f, 6f, 6f), 1e-4f, "u=0.5");
                playback.Advance(0.5f); // t=2.0 end: u=1 settles, Keep latches the terminal value.
                AssertVector(_transform.localPosition, new Vector3(8f, 8f, 8f), 1e-4f, "Keep holds the u=1 terminal value after the interval ends.");
                playback.Advance(0.75f);
                AssertVector(_transform.localPosition, new Vector3(8f, 8f, 8f), 1e-4f, "The kept terminal value persists until the session ends.");
            }

            AssertVector(_transform.localPosition, new Vector3(8f, 8f, 8f), 1e-4f,
                "Disposing the session clears the latch but does not undo the kept value.");

            // Large step crossing the whole interval settles u=1 for Keep.
            _transform.localPosition = baseline;
            _asset.tracks.Clear();
            Track(MakeNode("keep-big", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(4f, 4f, 4f),
                new Vector3(8f, 8f, 8f), 1f, 1f, end: ActTransformEndBehavior.Keep));
            using (var playback = StartPlayback())
            {
                playback.Advance(5f);
                AssertVector(_transform.localPosition, new Vector3(8f, 8f, 8f), 1e-4f, "Large step crossing end still settles u=1 for Keep.");
                Assert.That(playback.Time, Is.EqualTo(2f).Within(1e-5f));
            }

            // Runner natural completion keeps the terminal value; Stop leaves it as well.
            _transform.localPosition = baseline;
            _asset.tracks.Clear();
            Track(MakeNode("keep-natural", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Keep));
            PlayRunner();
            Runner.Tick(0.25f);
            AssertVector(_transform.localPosition, new Vector3(2.5f, 0f, 0f), 1e-4f, "u=0.25");
            Runner.Tick(0.75f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f).Within(1e-5f));
            AssertVector(_transform.localPosition, new Vector3(10f, 0f, 0f), 1e-4f, "Natural completion settles u=1 and keeps it.");
            Runner.Stop();
            AssertVector(_transform.localPosition, new Vector3(10f, 0f, 0f), 1e-4f, "Stop after natural completion keeps the kept value.");
        }

        [Test]
        public void Evaluate_LocalPosition_BigStepCrossingWholeInterval_RestoreLeavesNoResidue()
        {
            var baseline = new Vector3(1f, 2f, 3f);
            _transform.localPosition = baseline;
            Track(MakeNode("restore", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(4f, 4f, 4f),
                new Vector3(8f, 8f, 8f), 1f, 1f, end: ActTransformEndBehavior.Restore));

            using (var playback = StartPlayback())
            {
                playback.Advance(5f);
                Assert.That(playback.Time, Is.EqualTo(2f).Within(1e-5f), "Time is clamped to the Act duration.");
                AssertVectorExact(_transform.localPosition, baseline, "A big step crossing the whole Restore interval leaves no residue.");
                Assert.That(playback.ActiveCount, Is.EqualTo(0));
            }

            // Exactly landing on the exclusive end boundary: Restore already applied at t=end.
            _transform.localPosition = baseline;
            _asset.tracks.Clear();
            Track(MakeNode("restore-exact-end", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(4f, 4f, 4f),
                new Vector3(8f, 8f, 8f), 1f, 1f, end: ActTransformEndBehavior.Restore));
            using (var playback = StartPlayback())
            {
                playback.Advance(2f);
                AssertVectorExact(_transform.localPosition, baseline, "At t = end (half-open) Restore has already returned the baseline.");
            }
        }

        // ---------------------------------------------------------------- 求值：Euler Rotation

        [Test]
        public void Evaluate_EulerLocal_PerComponentLerp_AndPathFollowsFromToEulerValues()
        {
            _transform.localEulerAngles = new Vector3(10f, 20f, 30f);
            var baselineRotation = _transform.localRotation;
            var baselineEuler = _transform.localEulerAngles;
            Track(MakeNode("euler", ActTransformChannel.EulerRotation, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(90f, 180f, 90f), 0f, 1f));

            using (var playback = StartPlayback())
            {
                playback.Advance(0.25f);
                AssertEuler(_transform.localEulerAngles, new Vector3(22.5f, 45f, 22.5f), 0.05f, "Per-component euler lerp at u=0.25");
                playback.Advance(0.25f);
                AssertEuler(_transform.localEulerAngles, new Vector3(45f, 90f, 45f), 0.05f, "Per-component euler lerp at u=0.5");
                playback.Advance(0.5f);
                AssertRotation(_transform.localRotation, baselineRotation, 0.05f, "Restore returns the original local rotation");
                AssertEuler(_transform.localEulerAngles, baselineEuler, 0.05f, "Restore returns the original local euler angles");
            }

            // Short path is expressed by the from/to Euler values (350 -> 370 = +20 degrees), not by quaternion slerp.
            _asset.tracks.Clear();
            _transform.localRotation = Quaternion.identity;
            Track(MakeNode("short-path", ActTransformChannel.EulerRotation, ActTransformSpace.Local, new Vector3(350f, 0f, 0f),
                new Vector3(370f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Keep));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.25f);
                AssertEuler(_transform.localEulerAngles, new Vector3(355f, 0f, 0f), 0.05f, "350 -> 370 at u=0.25");
                playback.Advance(0.25f);
                AssertEuler(_transform.localEulerAngles, new Vector3(360f, 0f, 0f), 0.05f, "350 -> 370 at u=0.5 (360 reads back as 0)");
                AssertRotation(_transform.localRotation, Quaternion.identity, 0.05f, "Midpoint on the short path is the identity orientation");
                playback.Advance(0.25f);
                AssertEuler(_transform.localEulerAngles, new Vector3(365f, 0f, 0f), 0.05f, "350 -> 370 at u=0.75 (365 reads back as 5)");
                playback.Advance(0.25f);
                AssertEuler(_transform.localEulerAngles, new Vector3(10f, 0f, 0f), 0.05f, "350 -> 370 ends at 10 (370 modulo 360)");
            }

            // The raw Euler values decide the path: 350 -> 10 goes through 180 (no hidden shortest-path rewriting).
            _asset.tracks.Clear();
            _transform.localRotation = Quaternion.identity;
            Track(MakeNode("long-path", ActTransformChannel.EulerRotation, ActTransformSpace.Local, new Vector3(350f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Keep));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.25f); // raw euler 350 + (10-350)*0.25 = 265 (shortest-path slerp would give ~340)
                AssertRotation(_transform.localRotation, Quaternion.Euler(265f, 0f, 0f), 0.1f,
                    "Writing 350 -> 10 interpolates raw Euler components: u=0.25 is 265, not the -20 short path");
                Assert.That(Quaternion.Angle(_transform.localRotation, Quaternion.Euler(340f, 0f, 0f)), Is.GreaterThan(45f),
                    "No hidden shortest-path rewriting: u=0.25 is not 340.");
                playback.Advance(0.25f); // t=0.5: raw euler 180
                AssertRotation(_transform.localRotation, Quaternion.Euler(180f, 0f, 0f), 0.1f,
                    "The long path passes through 180 at u=0.5 (Euler(180,0,0) reads back as an equivalent angle triplet).");
                playback.Advance(0.25f); // t=0.75: raw euler 95
                AssertRotation(_transform.localRotation, Quaternion.Euler(95f, 0f, 0f), 0.1f,
                    "The long path continues 180 -> 95 at u=0.75.");
                playback.Advance(0.25f); // t=1.0 end: raw euler 10, Keep latches it.
                AssertRotation(_transform.localRotation, Quaternion.Euler(10f, 0f, 0f), 0.1f,
                    "350 -> 10 ends at 10 on the raw Euler path.");
            }
        }

        [Test]
        public void Evaluate_WorldEuler_WithRotatedParent_WritesWorldAnglesAndRestores()
        {
            var parent = NewGameObject("Act06_RotParent");
            parent.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
            Target.transform.SetParent(parent.transform, false);
            _transform.localRotation = Quaternion.identity;
            _transform.localPosition = Vector3.zero;
            _transform.localScale = Vector3.one;
            var baselineWorldEuler = _transform.eulerAngles;

            Track(MakeNode("world-euler", ActTransformChannel.EulerRotation, ActTransformSpace.World, new Vector3(0f, 0f, 0f),
                new Vector3(0f, 90f, 0f), 0f, 1f, end: ActTransformEndBehavior.Restore));

            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                AssertEuler(_transform.eulerAngles, new Vector3(0f, 45f, 0f), 0.1f, "World euler is written in world space at u=0.5");
                AssertRotation(_transform.localRotation, Quaternion.Euler(0f, -45f, 0f), 0.1f,
                    "World 45 degrees under a 90-degree parent is local -45 degrees (proves world-space write).");

                playback.Advance(0.5f);
                AssertRotation(_transform.localRotation, Quaternion.identity, 0.05f, "Restore returns the original local rotation");
                AssertEuler(_transform.eulerAngles, baselineWorldEuler, 0.05f, "Restore returns the original world euler angles");
            }
        }

        // ---------------------------------------------------------------- 求值：World Position / Scale

        [Test]
        public void Evaluate_WorldPosition_WithParent_ConvertsAndRestores()
        {
            var parent = NewGameObject("Act06_PosParent");
            parent.transform.position = new Vector3(10f, 20f, 30f);
            Target.transform.SetParent(parent.transform, false);
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            _transform.localScale = Vector3.one;
            var baselineLocal = _transform.localPosition;
            var baselineWorld = _transform.position; // (11, 22, 33)

            Track(MakeNode("world-pos", ActTransformChannel.Position, ActTransformSpace.World, new Vector3(0f, 0f, 0f),
                new Vector3(50f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Restore));

            using (var playback = StartPlayback())
            {
                playback.Advance(0.25f);
                AssertVector(_transform.position, new Vector3(12.5f, 0f, 0f), 1e-4f, "World position at u=0.25");
                AssertVector(_transform.localPosition, new Vector3(2.5f, -20f, -30f), 1e-4f, "World write is converted into local space");

                playback.Advance(0.25f);
                AssertVector(_transform.position, new Vector3(25f, 0f, 0f), 1e-4f, "World position at u=0.5");
                AssertVector(_transform.localPosition, new Vector3(15f, -20f, -30f), 1e-4f, "World u=0.5 -> local");

                playback.Advance(0.5f);
                AssertVector(_transform.position, baselineWorld, 1e-4f, "Restore returns the original world position");
                AssertVector(_transform.localPosition, baselineLocal, 1e-4f, "Restore under a parent returns the original local position");
            }

            // World Position + Keep holds the terminal world position.
            _asset.tracks.Clear();
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            Track(MakeNode("world-pos-keep", ActTransformChannel.Position, ActTransformSpace.World, new Vector3(0f, 0f, 0f),
                new Vector3(50f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Keep));
            using (var playback = StartPlayback())
            {
                playback.Advance(1f);
                AssertVector(_transform.position, new Vector3(50f, 0f, 0f), 1e-4f, "World Keep terminal at end");
                playback.Advance(0.5f);
                AssertVector(_transform.position, new Vector3(50f, 0f, 0f), 1e-4f, "World Keep terminal persists");
                AssertVector(_transform.localPosition, new Vector3(40f, -20f, -30f), 1e-4f, "Kept world position maps to local");
            }
        }

        [Test]
        public void Evaluate_LocalScale_RestoreAndKeep()
        {
            var baseline = new Vector3(2f, 3f, 4f);
            _transform.localScale = baseline;
            Track(MakeNode("scale-restore", ActTransformChannel.Scale, ActTransformSpace.Local, new Vector3(1f, 1f, 1f),
                new Vector3(5f, 5f, 5f), 1f, 1f, end: ActTransformEndBehavior.Restore));

            using (var playback = StartPlayback())
            {
                playback.Advance(0.999f);
                AssertVectorExact(_transform.localScale, baseline, "Before start Scale is untouched.");
                playback.Advance(0.001f); // t=1.0 enter u=0
                AssertVector(_transform.localScale, new Vector3(1f, 1f, 1f), 1e-5f, "Scale enter writes u=0 (from).");
                playback.Advance(0.5f);
                AssertVector(_transform.localScale, new Vector3(3f, 3f, 3f), 1e-4f, "Scale u=0.5");
                playback.Advance(0.5f);
                AssertVectorExact(_transform.localScale, baseline, "Scale Restore returns the exact original localScale.");
            }

            _asset.tracks.Clear();
            _transform.localScale = baseline;
            Track(MakeNode("scale-keep", ActTransformChannel.Scale, ActTransformSpace.Local, new Vector3(1f, 1f, 1f),
                new Vector3(5f, 5f, 5f), 0f, 1f, end: ActTransformEndBehavior.Keep));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                AssertVector(_transform.localScale, new Vector3(3f, 3f, 3f), 1e-4f, "Scale u=0.5 (Keep)");
                playback.Advance(0.5f);
                AssertVector(_transform.localScale, new Vector3(5f, 5f, 5f), 1e-4f, "Scale Keep leaves the terminal value.");
                playback.Advance(0.5f);
                AssertVector(_transform.localScale, new Vector3(5f, 5f, 5f), 1e-4f, "Scale Keep stays at terminal.");
            }
        }

        // ---------------------------------------------------------------- 曲线、边界结算、原值

        [Test]
        public void Evaluate_Curve_Overshoot_NonZeroStart_AndLinearDefault()
        {
            // Overshoot on y is applied: at u=0.5 curve=1.5 -> from + (to-from)*1.5.
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            var overshoot = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.5f, 1.5f), new Keyframe(1f, 1f));
            Track(MakeNode("overshoot", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 20f, 30f), 0f, 1f, curve: overshoot, end: ActTransformEndBehavior.Keep));

            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                AssertVector(_transform.localPosition, new Vector3(15f, 30f, 45f), 1e-4f, "Curve y overshoot must be applied.");
                playback.Advance(0.25f);
                Assert.That(_transform.localPosition.y, Is.GreaterThan(20f), "Overshoot segment keeps the value above the end value.");
                playback.Advance(0.25f);
                AssertVector(_transform.localPosition, new Vector3(10f, 20f, 30f), 1e-4f, "At u=1 the curve ends at 1 -> terminal value.");
            }

            // Non-zero y(0): entering writes the u=0 result of the curve formula, i.e. from + (to-from)*curve(0).
            _asset.tracks.Clear();
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            Track(MakeNode("curve-y0", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 20f, 30f), 0f, 1f, curve: AnimationCurve.Linear(0f, 0.25f, 1f, 1f),
                end: ActTransformEndBehavior.Keep));
            using (var playback = StartPlayback())
            {
                playback.Advance(0f); // first evaluation at t=0 enters the node and writes u=0.
                AssertVector(_transform.localPosition, new Vector3(2.5f, 5f, 7.5f), 1e-4f,
                    "u=0 uses the normalized curve: from + (to-from)*curve(0).");
                playback.Advance(0.5f);
                AssertVector(_transform.localPosition, new Vector3(6.25f, 12.5f, 18.75f), 1e-4f,
                    "u=0.5 with linear y(0)=0.25..1 -> curve 0.625.");
                playback.Advance(0.5f);
                AssertVector(_transform.localPosition, new Vector3(10f, 20f, 30f), 1e-4f,
                    "u=1 with curve y(1)=1 -> to; Keep holds the terminal value at the exclusive end.");
            }
            AssertVector(_transform.localPosition, new Vector3(10f, 20f, 30f), 1e-4f,
                "Keep persists after the session is disposed.");

            // Same custom curve with Restore: the terminal u=1 value is settled before exit (observer below), then baseline returns.
            _asset.tracks.Clear();
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            Track(MakeNode("curve-y0-restore", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 20f, 30f), 0f, 1f, curve: AnimationCurve.Linear(0f, 0.25f, 1f, 1f)));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                AssertVector(_transform.localPosition, new Vector3(6.25f, 12.5f, 18.75f), 1e-4f, "u=0.5 custom curve with Restore");
                playback.Advance(0.5f); // t=1.0 = exclusive end: Restore returns the exact baseline.
                AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f),
                    "Restore after a custom curve returns the exact baseline at t=end.");
            }
        }

        [Test]
        public void Boundary_UOneSettledBeforeExit_ThenRestoreBaselineOrKeepLatch()
        {
            // Track 0 registers the Transform channel pass; track 1 registers an observer pass after it.
            Track(MakeNode("restore", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 1f, 1f, end: ActTransformEndBehavior.Restore));
            var observer = new TransformObserverNode
            {
                id = "obs", start = 1f, length = 2f, observe = TransformObserveKind.LocalPosition
            };
            Track(observer);

            using (var playback = StartPlayback())
            {
                playback.Advance(1.5f); // enter at 1.0; target 1.5 -> u=0.5
                AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "u=0.5 at t=1.5");
                Assert.That(string.Join(";", observer.Samples), Is.EqualTo("1.5|5,0,0"));

                observer.Samples.Clear();
                playback.Advance(1f); // target 2.5: boundary at 2.0 must first settle u=1 (10), then exit/Restore, then target baseline.
                Assert.That(string.Join(";", observer.Samples), Is.EqualTo("2|10,0,0;2.5|1,2,3"),
                    "Crossing end: the u=1 terminal value is written at the boundary before exit; Restore then returns the baseline.");
                AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f), "Final baseline after Restore");
            }

            // Same boundary crossing in one big step gives the same order.
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            _asset.tracks.Clear();
            Track(MakeNode("restore-big", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 1f, 1f, end: ActTransformEndBehavior.Restore));
            var bigObserver = new TransformObserverNode
            {
                id = "obs", start = 1f, length = 2f, observe = TransformObserveKind.LocalPosition
            };
            Track(bigObserver);
            using (var playback = StartPlayback())
            {
                playback.Advance(2.5f);
                Assert.That(string.Join(";", bigObserver.Samples), Is.EqualTo("2|10,0,0;2.5|1,2,3"),
                    "Big step: at end@2.0 the u=1 value is written before exit, then baseline at target 2.5.");
            }

            // Keep: boundary flush sees u=1 with the node active; after exit the latch yields the same value at target.
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            _asset.tracks.Clear();
            Track(MakeNode("keep", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 1f, 1f, end: ActTransformEndBehavior.Keep));
            var keepObserver = new TransformObserverNode
            {
                id = "obs", start = 1f, length = 2f, observe = TransformObserveKind.LocalPosition
            };
            Track(keepObserver);
            using (var playback = StartPlayback())
            {
                playback.Advance(1.5f);
                keepObserver.Samples.Clear();
                playback.Advance(1f);
                Assert.That(string.Join(";", keepObserver.Samples), Is.EqualTo("2|10,0,0;2.5|10,0,0"),
                    "Keep: u=1 is settled at the boundary and the latch holds 10 at target 2.5.");
                AssertVector(_transform.localPosition, new Vector3(10f, 0f, 0f), 1e-4f, "Keep terminal value");
            }
        }

        [Test]
        public void Sequential_EndpointAdjacent_RestoreThenRestore_AndKeepThenRestoreUsesSessionBaseline()
        {
            // Baseline (1,2,3). A Restore [0,1) 0->10; B Restore [1,2) 20->40, endpoint-adjacent in the same track.
            Track(
                MakeNode("a", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                    new Vector3(10f, 0f, 0f), 0f, 1f),
                MakeNode("b", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(20f, 0f, 0f),
                    new Vector3(40f, 0f, 0f), 1f, 1f));
            Assert.That(Errors(_asset, Target), Is.Empty, DescribeProblems(ActValidator.Validate(_asset, Target)));

            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "A at u=0.5");
                playback.Advance(0.5f); // t=1.0: A ends (u=1 settles then Restore), B enters at u=0 -> B's value is the final value.
                AssertVector(_transform.localPosition, new Vector3(20f, 0f, 0f), 1e-4f, "At t=1.0 the half-open boundary belongs to B (u=0).");
                playback.Advance(0.5f);
                AssertVector(_transform.localPosition, new Vector3(30f, 0f, 0f), 1e-4f, "B at u=0.5");
                playback.Advance(0.5f);
                AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f), "B Restore returns the session baseline.");
            }

            // A Keep [0,1) then B Restore [1,2): Restore restores the value before the channel's first entry in the session.
            _asset.tracks.Clear();
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            Track(
                MakeNode("keep-a", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                    new Vector3(10f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Keep),
                MakeNode("restore-b", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(20f, 0f, 0f),
                    new Vector3(40f, 0f, 0f), 1f, 1f));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "Keep A at u=0.5");
                playback.Advance(0.5f); // t=1.0: A latches 10, B enters at 20.
                AssertVector(_transform.localPosition, new Vector3(20f, 0f, 0f), 1e-4f, "B starts its own from at t=1.0.");
                playback.Advance(0.5f);
                AssertVector(_transform.localPosition, new Vector3(30f, 0f, 0f), 1e-4f, "B at u=0.5");
                playback.Advance(0.5f); // t=2.0: B Restore -> the value captured before the channel's first entry (1,2,3), not A's latch.
                AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f),
                    "Restore returns the session original captured before first entry, not an earlier node's Keep latch.");
            }

            // A Keep [0,1) then a gap, then B Restore [2,3): the latch holds through the gap until the next entry replaces it.
            _asset.tracks.Clear();
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            Track(MakeNode("keep-gap", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Keep));
            Track(MakeNode("restore-later", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(20f, 0f, 0f),
                new Vector3(40f, 0f, 0f), 2f, 1f));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "Keep at u=0.5");
                playback.Advance(0.75f); // t=1.25: Keep latched at 10 through the gap.
                AssertVector(_transform.localPosition, new Vector3(10f, 0f, 0f), 1e-4f, "Keep latch persists through a gap.");
                playback.Advance(1f); // t=2.25: B entered at 2.0; u=0.25 -> 25.
                AssertVector(_transform.localPosition, new Vector3(25f, 0f, 0f), 1e-4f, "Next node on the channel replaces the latch with its own value.");
                playback.Advance(0.75f); // t=3.0: B Restore -> session baseline.
                AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f), "B Restore returns the session baseline after the gap.");
            }
        }

        [Test]
        public void Baseline_IsCapturedAtFirstEntry_NotAtCompile_ForForwardAndSeek()
        {
            Track(MakeNode("later", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 1f, 1f, end: ActTransformEndBehavior.Restore));

            using (var playback = StartPlayback())
            {
                // External change after session start, before the channel is entered for the first time.
                _transform.localPosition = new Vector3(7f, 8f, 9f);
                playback.Advance(0.5f);
                AssertVectorExact(_transform.localPosition, new Vector3(7f, 8f, 9f), "Before the first entry nothing is written.");
                playback.Advance(0.5f); // t=1.0 enter; baseline captured as (7,8,9); writes from.
                AssertVector(_transform.localPosition, new Vector3(0f, 0f, 0f), 1e-5f, "Enter writes u=0.");
                playback.Advance(0.5f);
                AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "u=0.5");
                playback.Advance(0.5f);
                AssertVectorExact(_transform.localPosition, new Vector3(7f, 8f, 9f),
                    "Restore returns the value captured just before the first entry into the channel.");
            }

            // Seek rebuilds keep the session baseline captured at first entry; they never re-read a mid-animation value.
            _asset.tracks.Clear();
            Track(MakeNode("later-seek", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 1f, 1f, end: ActTransformEndBehavior.Restore));
            _transform.localPosition = new Vector3(7f, 8f, 9f);
            using (var playback = StartPlayback())
            {
                Assert.That(playback.Seek(1.5f), Is.True);
                AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "Seek(1.5) builds from the captured baseline.");
                Assert.That(playback.Seek(0.25f), Is.True);
                AssertVectorExact(_transform.localPosition, new Vector3(7f, 8f, 9f),
                    "Seek before start writes back the captured baseline (not the mid-animation value).");
                Assert.That(playback.Seek(2.5f), Is.True);
                AssertVectorExact(_transform.localPosition, new Vector3(7f, 8f, 9f),
                    "Seek to the end restores the captured baseline.");
            }
        }

        // ---------------------------------------------------------------- Loop / 重播

        [Test]
        public void Loop_Keep_RewindsToBaselineEachRound_AndDoesNotAccumulate()
        {
            var baseline = new Vector3(1f, 2f, 3f);
            _transform.localPosition = baseline;
            Track(MakeNode("keep", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Keep));

            Runner.Loop = true;
            PlayRunner();

            Runner.Tick(0.5f); // round 1 u=0.5
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "Round 1 u=0.5");
            Runner.Tick(0.5f); // reaches end -> Keep would hold 10, then rewind resets to baseline for the next round.
            Assert.That(Runner.CurrentTime, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertVectorExact(_transform.localPosition, baseline, "Loop rewind returns the channel to the session baseline.");

            Runner.Tick(0.5f); // round 2: starts again from u=0 (no accumulation from the previous round's Keep).
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "Round 2 u=0.5 starts from baseline, not from the kept terminal.");
            Runner.Tick(0.25f);
            AssertVector(_transform.localPosition, new Vector3(7.5f, 0f, 0f), 1e-4f, "Round 2 u=0.75");
            Runner.Tick(0.25f); // end of round 2 -> rewind
            Assert.That(Runner.CurrentTime, Is.EqualTo(0f).Within(1e-5f));
            AssertVectorExact(_transform.localPosition, baseline, "Every loop round resets to the baseline.");

            Runner.Tick(0.1f); // round 3 u=0.1
            AssertVector(_transform.localPosition, new Vector3(1f, 0f, 0f), 1e-4f, "Round 3 u=0.1");
            Runner.Stop(); // active Keep node keeps its current value at stop.
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertVector(_transform.localPosition, new Vector3(1f, 0f, 0f), 1e-4f, "Stop mid-interval: Keep retains the current value, not the terminal.");
        }

        [Test]
        public void Replay_AfterStop_RestoresBaselineAndRepeatsDeterministically()
        {
            var baseline = new Vector3(1f, 2f, 3f);
            _transform.localPosition = baseline;
            Track(MakeNode("restore", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Restore));

            PlayRunner();
            Runner.Tick(0.5f);
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "First play u=0.5");
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0f));
            AssertVectorExact(_transform.localPosition, baseline, "Stop mid-interval: Restore returns the exact baseline.");

            // Replay a new session: same deterministic values, baseline untouched.
            PlayRunner();
            Runner.Tick(0.5f);
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "Replay u=0.5");
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertVectorExact(_transform.localPosition, baseline, "Replay natural completion restores the baseline.");
        }

        [Test]
        public void Replay_AfterKeepEnds_CapturesCurrentAsNewSessionBaseline()
        {
            var original = new Vector3(1f, 2f, 3f);
            _transform.localPosition = original;
            var node = MakeNode("keep", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Keep);
            Track(node);

            PlayRunner();
            Runner.Tick(1f); // natural completion: terminal (10,0,0) kept.
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertVector(_transform.localPosition, new Vector3(10f, 0f, 0f), 1e-4f, "Keep leaves the terminal value.");
            Runner.Stop();
            AssertVector(_transform.localPosition, new Vector3(10f, 0f, 0f), 1e-4f, "Stop after completion leaves the kept value.");

            // Replay the same Keep node: a new session restarts from the node's from value, not from the stale latch.
            PlayRunner();
            Runner.Tick(0.5f);
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "Replay restarts the interpolation at u=0.5.");
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertVector(_transform.localPosition, new Vector3(10f, 0f, 0f), 1e-4f, "Replay ends at the terminal value again.");
            Runner.Stop();

            // A new session captures the current value (10,0,0) as its baseline before the channel's first entry.
            node.endBehavior = ActTransformEndBehavior.Restore;
            PlayRunner();
            Runner.Tick(0.5f);
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "New session u=0.5");
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertVectorExact(_transform.localPosition, new Vector3(10f, 0f, 0f),
                "A new session's original is the current value before its first entry into the channel.");
        }

        // ---------------------------------------------------------------- Seek

        private struct TargetPose
        {
            public Vector3 Position;
            public Vector3 Euler;
            public Vector3 Scale;
        }

        private TargetPose CapturePose()
        {
            return new TargetPose
            {
                Position = _transform.localPosition,
                Euler = _transform.localEulerAngles,
                Scale = _transform.localScale
            };
        }

        private void AssertPose(TargetPose actual, TargetPose expected, string context)
        {
            AssertVector(actual.Position, expected.Position, 2e-3f, context + " localPosition");
            AssertEuler(actual.Euler, expected.Euler, 0.1f, context + " localEulerAngles");
            AssertVector(actual.Scale, expected.Scale, 2e-3f, context + " localScale");
        }

        private void ResetSeekBaseline()
        {
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            _transform.localEulerAngles = new Vector3(10f, 20f, 30f);
            _transform.localScale = new Vector3(2f, 3f, 4f);
        }

        private void BuildSeekScenario()
        {
            // Baseline: position (1,2,3), euler (10,20,30), scale (2,3,4); duration 2.0s.
            Track(MakeNode("keep-pos", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 0.25f, 0.75f, end: ActTransformEndBehavior.Keep));
            Track(MakeNode("restore-pos", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(20f, 0f, 0f),
                new Vector3(40f, 0f, 0f), 1.25f, 0.75f, end: ActTransformEndBehavior.Restore));
            Track(MakeNode("keep-euler", ActTransformChannel.EulerRotation, ActTransformSpace.Local, new Vector3(10f, 0f, 0f),
                new Vector3(40f, 0f, 0f), 0f, 1.5f, end: ActTransformEndBehavior.Keep));
            Track(MakeNode("restore-scale", ActTransformChannel.Scale, ActTransformSpace.Local, new Vector3(1f, 1f, 1f),
                new Vector3(3f, 1f, 1f), 0.5f, 1f, end: ActTransformEndBehavior.Restore));
        }

        [Test]
        public void Seek_MatchesForwardPlayback_AcrossChannelsBoundariesRestoreKeep_AndRunnerSeek()
        {
            ResetSeekBaseline();
            BuildSeekScenario();
            Assert.That(Errors(_asset, Target), Is.Empty, DescribeProblems(ActValidator.Validate(_asset, Target)));

            var times = new[] { 0f, 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f };
            var forward = new Dictionary<float, TargetPose>();
            using (var playback = StartPlayback())
            {
                for (var i = 0; i < times.Length; i++)
                {
                    playback.Advance(i == 0 ? 0f : 0.25f);
                    forward[times[i]] = CapturePose();
                }
            }

            // Hand-calculated spot checks (independent of the implementation's own snapshots).
            AssertVector(forward[0f].Position, new Vector3(1f, 2f, 3f), 1e-4f, "t=0 position baseline");
            AssertEuler(forward[0f].Euler, new Vector3(10f, 0f, 0f), 0.05f, "t=0 Keep Euler entered at u=0");
            AssertVector(forward[0.5f].Position, new Vector3(10f / 3f, 0f, 0f), 2e-3f, "t=0.5 position: u=(0.5-0.25)/0.75=1/3");
            AssertEuler(forward[0.5f].Euler, new Vector3(20f, 0f, 0f), 0.05f, "t=0.5 euler: u=1/3 of 10..40 = 20");
            AssertVector(forward[0.5f].Scale, new Vector3(1f, 1f, 1f), 1e-4f, "t=0.5 scale entered at u=0");
            AssertVector(forward[1f].Position, new Vector3(10f, 0f, 0f), 0.02f, "t=1.0 position: Keep latched terminal 10");
            AssertVector(forward[1f].Scale, new Vector3(2f, 1f, 1f), 2e-3f, "t=1.0 scale u=0.5 -> (2,1,1)");
            AssertVector(forward[1.5f].Position, new Vector3(80f / 3f, 0f, 0f), 5e-3f, "t=1.5 position: B u=1/3 -> 26.6667");
            AssertEuler(forward[1.5f].Euler, new Vector3(40f, 0f, 0f), 0.05f, "t=1.5 euler: Keep latched 40");
            AssertVector(forward[1.5f].Scale, new Vector3(2f, 3f, 4f), 1e-4f, "t=1.5 scale restored to baseline");
            AssertVector(forward[2f].Position, new Vector3(1f, 2f, 3f), 2e-3f, "t=2.0 position: Restore returns baseline");
            AssertEuler(forward[2f].Euler, new Vector3(40f, 0f, 0f), 0.05f, "t=2.0 euler: Keep latch remains 40");
            AssertVector(forward[2f].Scale, new Vector3(2f, 3f, 4f), 1e-4f, "t=2.0 scale baseline");

            // Fresh session: Seek to each time in a shuffled order must equal the forward playback pose.
            ResetSeekBaseline();
            using (var playback = StartPlayback())
            {
                var seekOrder = new[] { 1.5f, 0.5f, 2f, 0f, 1f, 1.75f, 0.25f, 2.5f, 0.75f, 1.25f, -1f, 0f, 2f, 0.5f };
                foreach (var requested in seekOrder)
                {
                    var expectedTime = Mathf.Clamp(requested, 0f, 2f);
                    Assert.That(playback.Seek(requested), Is.True, "Seek(" + requested + ")");
                    AssertPose(CapturePose(), forward[expectedTime], "Seek(" + requested + ") vs forward at t=" + expectedTime);
                }
            }

            // Runner.Seek while Playing / Paused matches forward values too, and Stop settles Keep/Restore per channel.
            ResetSeekBaseline();
            PlayRunner();
            Runner.Tick(0.25f);
            AssertPose(CapturePose(), forward[0.25f], "Runner forward t=0.25");

            Assert.That(Runner.Seek(1.5f), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertPose(CapturePose(), forward[1.5f], "Runner.Seek(1.5) while Playing");

            Runner.Pause();
            Assert.That(Runner.Seek(2f), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Paused));
            AssertPose(CapturePose(), forward[2f], "Runner.Seek(2.0) while Paused");

            Assert.That(Runner.Seek(0.5f), Is.True);
            AssertPose(CapturePose(), forward[0.5f], "Runner.Seek(0.5) while Paused");
            Runner.Resume();
            Runner.Tick(0.25f);
            AssertPose(CapturePose(), forward[0.75f], "Forward tick after Seek(0.5) -> t=0.75");

            // Stop at t=0.75: keep-pos is active Keep -> current (6.6667,0,0); keep-euler is still active Keep -> current 25;
            // restore-scale is active Restore -> baseline (2,3,4).
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertVector(_transform.localPosition, new Vector3(20f / 3f, 0f, 0f), 3e-3f,
                "Stop at t=0.75: the active Keep position keeps its current u=2/3 value.");
            AssertEuler(_transform.localEulerAngles, new Vector3(25f, 0f, 0f), 0.05f,
                "Stop at t=0.75: the still-active Keep Euler keeps its current u=0.5 value (10..40 -> 25).");
            AssertVector(_transform.localScale, new Vector3(2f, 3f, 4f), 2e-3f,
                "Stop at t=0.75: Restore scale returns the baseline.");
        }

        // ---------------------------------------------------------------- 时间伸缩 / 会话隔离 / 并行

        [Test]
        public void TimeStretch_DoesNotApplyToTransformNodes_SpeedOnlyScalesPlaybackTime()
        {
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            Track(MakeNode("stretch", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(100f, 0f, 0f), 0f, 4f));
            Runner.Speed = 2f;
            PlayRunner();
            Runner.Tick(0.5f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f).Within(1e-5f));
            AssertVector(_transform.localPosition, new Vector3(25f, 0f, 0f), 1e-3f,
                "Transform uses u=(t-start)/length; Speed scales time, not a stretch rate.");
            Runner.Stop();
            AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f), "Stop restores baseline.");

            Runner.Speed = 1f;
            _asset.tracks.Clear();
            Track(MakeNode("length2", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(100f, 0f, 0f), 0f, 2f));
            PlayRunner();
            Runner.Tick(0.5f);
            AssertVector(_transform.localPosition, new Vector3(25f, 0f, 0f), 1e-3f,
                "Same u=0.25 at a different length: length only changes the u mapping (no time-stretch rate).");
            Runner.Stop();
            AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f), "Stop restores baseline.");
        }

        [Test]
        public void Sessions_AreIsolated_BaselineCapturedPerSession_AndNodeDataNotMutated()
        {
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            var keepA = MakeNode("keep-a", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 0f, 1f, end: ActTransformEndBehavior.Keep);
            var restoreB = MakeNode("restore-b", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 1f, 3f, end: ActTransformEndBehavior.Restore);
            Track(keepA);
            Track(restoreB);

            var secondRunner = NewRunner("Act06_SecondTarget", out var secondGo);
            secondGo.transform.localPosition = new Vector3(100f, 0f, 0f);
            secondGo.transform.localScale = Vector3.one;

            using var first = StartPlayback();
            using var second = ActPlayback.Compile(_asset, secondGo, secondRunner, null);
            Assert.That(second.HasErrors, Is.False, DescribeProblems(second.Problems));
            Assert.That(second.Prepare(null), Is.True);

            first.Advance(0.5f);
            second.Advance(0.5f);
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "First target: u=0.5 of Keep A");
            AssertVector(secondGo.transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f,
                "Second target: node values are absolute (u=0.5 of from 0 -> to 10); each session captures its own baseline for Restore.");

            first.Advance(0.5f); // t=1.0: Keep A latches 10, Restore B enters at u=0
            second.Advance(0.5f);
            AssertVector(_transform.localPosition, new Vector3(0f, 0f, 0f), 1e-4f, "At t=1.0 B enters at 0");
            AssertVector(secondGo.transform.localPosition, new Vector3(0f, 0f, 0f), 1e-4f, "Second target at t=1.0");

            first.Dispose();
            AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f),
                "Disposing the first session restores its own baseline (1,2,3).");
            Assert.That(second.HasErrors, Is.False);
            second.Advance(1f); // t=2.0: B u=1/3 -> 10/3
            AssertVector(secondGo.transform.localPosition, new Vector3(10f / 3f, 0f, 0f), 2e-3f,
                "Disposing one session must not affect another.");
            second.Advance(2f); // t=4.0: B Restore -> baseline 100
            AssertVector(secondGo.transform.localPosition, new Vector3(100f, 0f, 0f), 2e-3f, "Second session restores its own baseline.");
            AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f),
                "The first target is untouched after its session was disposed.");
            second.Dispose();

            // Shared node data stays untouched: the runtime never writes back to the Act.
            Assert.That(keepA.channel, Is.EqualTo(ActTransformChannel.Position));
            Assert.That(keepA.space, Is.EqualTo(ActTransformSpace.Local));
            Assert.That(keepA.fromValue, Is.EqualTo(new Vector3(0f, 0f, 0f)));
            Assert.That(keepA.toValue, Is.EqualTo(new Vector3(10f, 0f, 0f)));
            Assert.That(keepA.endBehavior, Is.EqualTo(ActTransformEndBehavior.Keep));
            Assert.That(keepA.start, Is.EqualTo(0f));
            Assert.That(keepA.length, Is.EqualTo(1f));
            Assert.That(keepA.curve.length, Is.EqualTo(2));
            Assert.That(restoreB.start, Is.EqualTo(1f));
            Assert.That(restoreB.length, Is.EqualTo(3f));
            Assert.That(restoreB.endBehavior, Is.EqualTo(ActTransformEndBehavior.Restore));
            Assert.That(_asset.tracks[0].nodes[0], Is.SameAs(keepA));
            Assert.That(_asset.tracks[1].nodes[0], Is.SameAs(restoreB));
        }

        [Test]
        public void Parallel_ChannelsOnSameTarget_WriteIndependently_AndRestoreBaselines()
        {
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            _transform.localEulerAngles = new Vector3(10f, 20f, 30f);
            _transform.localScale = new Vector3(2f, 3f, 4f);
            var baselineRotation = _transform.localRotation;

            Track(MakeNode("pos", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(20f, 0f, 0f), 0f, 2f));
            Track(MakeNode("euler", ActTransformChannel.EulerRotation, ActTransformSpace.Local, new Vector3(30f, 0f, 0f),
                new Vector3(60f, 0f, 0f), 0f, 2f));
            Track(MakeNode("scale", ActTransformChannel.Scale, ActTransformSpace.Local, new Vector3(1f, 1f, 1f),
                new Vector3(5f, 5f, 5f), 0f, 2f));
            Assert.That(Errors(_asset, Target), Is.Empty, DescribeProblems(ActValidator.Validate(_asset, Target)));

            using (var playback = StartPlayback())
            {
                playback.Advance(1f); // u=0.5
                AssertVector(_transform.localPosition, new Vector3(10f, 0f, 0f), 1e-4f, "Position u=0.5");
                AssertEuler(_transform.localEulerAngles, new Vector3(45f, 0f, 0f), 0.05f, "Euler u=0.5");
                AssertVector(_transform.localScale, new Vector3(3f, 3f, 3f), 1e-4f, "Scale u=0.5");

                playback.Advance(0.5f); // u=0.75
                AssertVector(_transform.localPosition, new Vector3(15f, 0f, 0f), 1e-4f, "Position u=0.75");
                AssertEuler(_transform.localEulerAngles, new Vector3(52.5f, 0f, 0f), 0.05f, "Euler u=0.75");
                AssertVector(_transform.localScale, new Vector3(4f, 4f, 4f), 1e-4f, "Scale u=0.75");

                playback.Advance(0.5f); // end: all Restore
                AssertVectorExact(_transform.localPosition, new Vector3(1f, 2f, 3f), "Position baseline restored");
                AssertRotation(_transform.localRotation, baselineRotation, 0.05f, "Euler baseline restored");
                AssertEuler(_transform.localEulerAngles, new Vector3(10f, 20f, 30f), 0.05f, "Euler baseline angles restored");
                AssertVectorExact(_transform.localScale, new Vector3(2f, 3f, 4f), "Scale baseline restored");
            }
        }

        [Test]
        public void Parallel_LocalAndWorldPosition_WriteInFixedChannelOrder_AndRestoreBaselines()
        {
            var parent = NewGameObject("Act06_ParallelParent");
            parent.transform.position = new Vector3(10f, 0f, 0f);
            Target.transform.SetParent(parent.transform, false);
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            _transform.localScale = Vector3.one;

            Track(MakeNode("local-pos", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 2f, 3f),
                new Vector3(20f, 2f, 3f), 0f, 2f));
            Track(MakeNode("world-pos", ActTransformChannel.Position, ActTransformSpace.World, new Vector3(10f, 2f, 3f),
                new Vector3(110f, 2f, 3f), 0f, 2f));
            Assert.That(Errors(_asset, Target), Is.Empty,
                "Local and World position are separate channels and may run in parallel: " +
                DescribeProblems(ActValidator.Validate(_asset, Target)));

            using (var playback = StartPlayback())
            {
                playback.Advance(1f); // u=0.5: Local writes (10,2,3)->world(20,2,3); then World writes (60,2,3)->local(50,2,3).
                AssertVector(_transform.position, new Vector3(60f, 2f, 3f), 1e-4f, "World position is written last in the fixed channel order.");
                AssertVector(_transform.localPosition, new Vector3(50f, 2f, 3f), 1e-4f, "Local position follows the world write.");

                playback.Advance(1f); // end: both Restore; Local baseline then World baseline -> original pose.
                AssertVector(_transform.position, new Vector3(11f, 2f, 3f), 1e-4f, "World baseline restored");
                AssertVector(_transform.localPosition, new Vector3(1f, 2f, 3f), 2e-3f, "Local baseline restored");
            }
        }

        [Test]
        public void Stop_MidInterval_RestoreReturnsBaseline_KeepKeepsCurrentValue()
        {
            var baseline = new Vector3(1f, 2f, 3f);
            _transform.localPosition = baseline;
            Track(MakeNode("restore", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 0f, 2f, end: ActTransformEndBehavior.Restore));
            PlayRunner();
            Runner.Tick(1f); // u=0.5 -> 5
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "u=0.5");
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertVectorExact(_transform.localPosition, baseline, "Restore on Stop removes the contribution and returns the exact baseline.");

            _asset.tracks.Clear();
            _transform.localPosition = baseline;
            Track(MakeNode("keep", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 0f, 0f), 0f, 2f, end: ActTransformEndBehavior.Keep));
            PlayRunner();
            Runner.Tick(1f); // u=0.5 -> 5
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f, "u=0.5");
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertVector(_transform.localPosition, new Vector3(5f, 0f, 0f), 1e-4f,
                "Keep on Stop retains the current value (5 at u=0.5), not the terminal 10.");
        }
    }
}
