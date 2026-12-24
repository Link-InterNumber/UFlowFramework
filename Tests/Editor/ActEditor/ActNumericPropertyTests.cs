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
    /// 05 数值属性节点接缝：校验（类型/字段/数值/static/只读/组件缺失/曲线）、求值（float/int/double、
    /// 私有 [SerializeField]、继承字段、曲线过冲/常量、int 中点远离零）、边界半开与 u=1 结算、Restore/Keep、
    /// 按固定顺序的 Override/Add/Multiply 混合、Keep latch 位置、Loop/Seek/Stop 会话语义与每次只写一次最终值。
    /// </summary>
    public class ActNumericPropertyTests : ActRuntimeTestBase
    {
        private ActAsset _asset;
        private ActNumericTestTarget _target;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
            _target = Target.AddComponent<ActNumericTestTarget>();
            _target.ResetValues();
            ActNumericMixer.DiagnosticTargetWrites = 0;
        }

        [TearDown]
        public void TearDown()
        {
            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }
        }

        private ActTrack Track(params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(_asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            _asset.tracks.Add(track);
            return track;
        }

        private static ActNumericPropertyNode Numeric(
            string id,
            string field,
            double from,
            double to,
            float start,
            float length,
            Type componentType = null,
            string declaringType = null,
            ActNumericBlendMode blend = ActNumericBlendMode.Override,
            ActNumericEndBehavior end = ActNumericEndBehavior.Restore,
            AnimationCurve curve = null)
        {
            return new ActNumericPropertyNode
            {
                id = id,
                componentTypeName = (componentType ?? typeof(ActNumericTestTarget)).AssemblyQualifiedName,
                fieldName = field,
                fieldDeclaringTypeName = declaringType ?? string.Empty,
                fromValue = from,
                toValue = to,
                start = start,
                length = length,
                curve = curve ?? AnimationCurve.Linear(0f, 0f, 1f, 1f),
                blendMode = blend,
                endBehavior = end
            };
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

        private static string JoinSamples(IEnumerable<string> samples)
        {
            return string.Join(";", samples);
        }

        private static List<string> NumericErrors(ActAsset asset, GameObject target = null)
        {
            var problems = ActValidator.Validate(asset, target);
            return problems.Where(p => p.IsError).Select(p => (p.TrackIndex + ":" + p.NodeIndex + ":" + p.NodeId + ":" + p.Message)).ToList();
        }

        // ---------------------------------------------------------------- 发现与默认值

        [Test]
        public void Discovery_IsBuiltInNumericPropertyNode_WithSpecDefaults()
        {
            var descriptor = ActNodeRegistry.Find(typeof(ActNumericPropertyNode));
            Assert.That(descriptor, Is.Not.Null, "数值属性节点必须被节点库自动发现。");
            Assert.That(descriptor.Category, Is.EqualTo("属性"));
            Assert.That(descriptor.DisplayName, Is.EqualTo("数值属性"));
            Assert.That(descriptor.PlayModeOnly, Is.False, "数值属性在 EditMode 预览中可执行。");
            Assert.That(ActNodeRegistry.Categories, Does.Contain("属性"));
            Assert.That(ActNodeRegistry.Search("属性", "数值").Select(d => d.NodeType), Does.Contain(typeof(ActNumericPropertyNode)));

            var created = descriptor.CreateNode();
            Assert.That(created, Is.TypeOf<ActNumericPropertyNode>());
            var node = (ActNumericPropertyNode)created;
            Assert.That(node.componentTypeName, Is.EqualTo(string.Empty));
            Assert.That(node.fieldName, Is.EqualTo(string.Empty));
            Assert.That(node.fromValue, Is.EqualTo(0.0));
            Assert.That(node.toValue, Is.EqualTo(1.0));
            Assert.That(node.blendMode, Is.EqualTo(ActNumericBlendMode.Override));
            Assert.That(node.endBehavior, Is.EqualTo(ActNumericEndBehavior.Restore));
            Assert.That(node.curve, Is.Not.Null);
            Assert.That(node.curve.length, Is.EqualTo(2), "默认曲线为线性两点。");
            Assert.That(node.curve.keys[0].time, Is.EqualTo(0f));
            Assert.That(node.curve.keys[0].value, Is.EqualTo(0f));
            Assert.That(node.curve.keys[1].time, Is.EqualTo(1f));
            Assert.That(node.curve.keys[1].value, Is.EqualTo(1f));
            Assert.That(node.curve.Evaluate(0.25f), Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(node.curve.Evaluate(0.75f), Is.EqualTo(0.75f).Within(1e-5f));
            Assert.That(node.id, Is.Not.Null.And.Not.Empty);
        }

        // ---------------------------------------------------------------- 校验

        [Test]
        public void Validate_EmptyComponentTypeAndFieldName_AreLocatedErrors()
        {
            var fresh = new ActNumericPropertyNode { id = "fresh-node" };
            Track(fresh);
            var errors = ActValidator.Validate(_asset, Target);
            Assert.That(errors.Any(p => p.IsError && p.NodeId == "fresh-node" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                         p.Message.Contains("组件类型")), Is.True, DescribeProblems(errors));

            _asset.tracks.Clear();
            var noField = Numeric("no-field", string.Empty, 0, 1, 0f, 1f);
            Track(noField);
            errors = ActValidator.Validate(_asset, Target);
            Assert.That(errors.Any(p => p.IsError && p.NodeId == "no-field" && p.Message.Contains("字段")), Is.True,
                DescribeProblems(errors));
            Assert.That(errors.Any(p => p.Message.Contains("组件类型")), Is.False, "合法组件类型不应报组件错误：" + DescribeProblems(errors));

            _asset.tracks.Clear();
            var unknownType = new ActNumericPropertyNode
            {
                id = "unknown-type", componentTypeName = "No.Such.Component, NoSuchAssembly", fieldName = "speed"
            };
            Track(unknownType);
            errors = ActValidator.Validate(_asset, Target);
            Assert.That(errors.Any(p => p.IsError && p.NodeId == "unknown-type" && p.Message.Contains("组件类型")), Is.True,
                DescribeProblems(errors));

            _asset.tracks.Clear();
            var nonComponent = new ActNumericPropertyNode
            {
                id = "non-component", componentTypeName = typeof(string).AssemblyQualifiedName, fieldName = "Length"
            };
            Track(nonComponent);
            errors = ActValidator.Validate(_asset, Target);
            Assert.That(errors.Any(p => p.IsError && p.NodeId == "non-component" && p.Message.Contains("组件类型")), Is.True,
                DescribeProblems(errors));

            _asset.tracks.Clear();
            var abstractComponent = new ActNumericPropertyNode
            {
                id = "abstract-component", componentTypeName = typeof(ActNumericAbstractTestComponent).AssemblyQualifiedName,
                fieldName = "amount"
            };
            Track(abstractComponent);
            errors = ActValidator.Validate(_asset, Target);
            Assert.That(errors.Any(p => p.IsError && p.NodeId == "abstract-component" && p.Message.Contains("抽象")), Is.True,
                DescribeProblems(errors));
        }

        [Test]
        public void Validate_UnknownFields_NonNumeric_Static_Readonly_Const_Property_AndUnserializedPrivate_AreErrors()
        {
            var cases = new (string field, string declaring, string[] expectedTokens)[]
            {
                ("missingField", null, new[] { "字段", "missingField" }),
                ("label", null, new[] { "数值", "label" }),
                ("flag", null, new[] { "数值", "flag" }),
                ("vector", null, new[] { "数值", "vector" }),
                ("PropertyValue", null, new[] { "实例字段", "PropertyValue" }),
                ("StaticValue", null, new[] { "静态", "StaticValue" }),
                ("ReadonlyValue", null, new[] { "只读", "ReadonlyValue" }),
                ("ConstValue", null, new[] { "只读", "ConstValue" }),
                ("_privateUnserialized", null, new[] { "序列化", "_privateUnserialized" }),
                ("speed", "UnityEngine.Transform", new[] { "声明类型", "speed" }),
                ("speed", "No.Such.DeclaringType", new[] { "声明类型", "No.Such.DeclaringType" })
            };

            foreach (var testCase in cases)
            {
                _asset.tracks.Clear();
                var node = Numeric("case-" + testCase.field, testCase.field, 0, 1, 0f, 1f, declaringType: testCase.declaring);
                Track(node);
                var problems = ActValidator.Validate(_asset, Target);
                var errors = problems.Where(p => p.IsError).ToList();
                Assert.That(errors, Is.Not.Empty, "Expected a located Error for field " + testCase.field +
                                                  " declaring " + (testCase.declaring ?? "<auto>"));
                Assert.That(errors.Any(p => p.NodeId == "case-" + testCase.field && p.TrackIndex == 0 && p.NodeIndex == 0), Is.True,
                    "Error must carry nodeId/track/node location: " + DescribeProblems(problems));
                foreach (var token in testCase.expectedTokens)
                {
                    Assert.That(errors.Any(p => p.Message.Contains(token)), Is.True,
                        "Error for " + testCase.field + " should mention '" + token + "': " + DescribeProblems(problems));
                }
            }
        }

        [Test]
        public void Validate_InvalidEnums_CurveAndRange_AreErrors()
        {
            var baseline = Numeric("ok", "speed", 0, 1, 0f, 1f);
            Track(baseline);
            Assert.That(NumericErrors(_asset, Target), Is.Empty);

            _asset.tracks.Clear();
            Track(Numeric("bad-blend", "speed", 0, 1, 0f, 1f, blend: (ActNumericBlendMode)99));
            Assert.That(NumericErrors(_asset, Target).Any(m => m.Contains("混合方式")), Is.True);
            _asset.tracks.Clear();
            Track(Numeric("bad-end", "speed", 0, 1, 0f, 1f, end: (ActNumericEndBehavior)99));
            Assert.That(NumericErrors(_asset, Target).Any(m => m.Contains("结束行为")), Is.True);

            _asset.tracks.Clear();
            var nullCurve = Numeric("null-curve", "speed", 0, 1, 0f, 1f);
            nullCurve.curve = null;
            Track(nullCurve);
            Assert.That(NumericErrors(_asset, Target).Any(m => m.Contains("曲线")), Is.True);

            _asset.tracks.Clear();
            Track(Numeric("empty-curve", "speed", 0, 1, 0f, 1f, curve: new AnimationCurve()));
            Assert.That(NumericErrors(_asset, Target).Any(m => m.Contains("曲线")), Is.True);

            _asset.tracks.Clear();
            Track(Numeric("x-above-one", "speed", 0, 1, 0f, 1f,
                curve: new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(1.5f, 1f))));
            Assert.That(NumericErrors(_asset, Target).Any(m => m.Contains("0..1")), Is.True);

            _asset.tracks.Clear();
            Track(Numeric("x-below-zero", "speed", 0, 1, 0f, 1f,
                curve: new AnimationCurve(new Keyframe(-0.25f, 0f), new Keyframe(1f, 1f))));
            Assert.That(NumericErrors(_asset, Target).Any(m => m.Contains("0..1")), Is.True);

            _asset.tracks.Clear();
            Track(Numeric("unsorted", "speed", 0, 1, 0f, 1f,
                curve: new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.5f, 0.5f), new Keyframe(0.5f, 0.75f), new Keyframe(1f, 1f))));
            Assert.That(NumericErrors(_asset, Target).Any(m => m.Contains("递增") || m.Contains("曲线")), Is.True,
                "Duplicate key x values are rejected as non-increasing.");

            _asset.tracks.Clear();
            Track(Numeric("nan-from", "speed", double.NaN, 1, 0f, 1f));
            Assert.That(NumericErrors(_asset, Target).Any(m => m.Contains("起值")), Is.True);
            _asset.tracks.Clear();
            Track(Numeric("inf-to", "speed", 0, double.PositiveInfinity, 0f, 1f));
            Assert.That(NumericErrors(_asset, Target).Any(m => m.Contains("终值")), Is.True);
            // Overshoot on y is explicitly allowed.
            _asset.tracks.Clear();
            Track(Numeric("overshoot-ok", "speed", 0, 10, 0f, 1f,
                curve: new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.5f, 1.8f), new Keyframe(1f, 1f))));
            Assert.That(NumericErrors(_asset, Target), Is.Empty);
        }

        [Test]
        public void Validate_InheritedAndPrivateSerializedFields_Pass()
        {
            _asset.tracks.Clear();
            foreach (var node in new[]
                     {
                         Numeric("inherited-public", "inheritedPublic", 0, 1, 0f, 1f, declaringType: typeof(ActNumericTestBase).FullName),
                         Numeric("inherited-private", "_inheritedInt", 0, 1, 0f, 1f, declaringType: typeof(ActNumericTestBase).FullName),
                         Numeric("private-serialized", "_hidden", 0, 1, 0f, 1f),
                         Numeric("private-double", "_hiddenDouble", 0, 1, 0f, 1f),
                         Numeric("auto-declaring", "speed", 0, 1, 0f, 1f)
                     })
            {
                Track(node);
            }

            Assert.That(NumericErrors(_asset, Target), Is.Empty, "Inherited/public/[SerializeField] private numeric fields are valid.");

            // Structural validation with no target still accepts valid bindings.
            Assert.That(NumericErrors(_asset, null), Is.Empty);
        }

        [Test]
        public void Validate_MissingComponentOnTarget_IsError_OnlyWhenTargetProvided()
        {
            var missing = new ActNumericPropertyNode
            {
                id = "needs-component",
                componentTypeName = typeof(ActNumericTestTarget).AssemblyQualifiedName,
                fieldName = "speed",
                fromValue = 0,
                toValue = 2,
                start = 0f,
                length = 1f
            };
            Track(missing);

            Assert.That(NumericErrors(_asset, null), Is.Empty, "Structural validation without a target must pass.");
            var other = NewGameObject("Act05_NoNumericComponentTarget");
            var errors = ActValidator.Validate(_asset, other);
            Assert.That(errors.Any(p => p.IsError && p.NodeId == "needs-component" && p.Message.Contains("缺少组件") &&
                                         p.Message.Contains("ActNumericTestTarget")), Is.True, DescribeProblems(errors));

            other.AddComponent<ActNumericTestTarget>();
            Assert.That(NumericErrors(_asset, other), Is.Empty, "Once the component exists, validation passes.");
        }

        [Test]
        public void Validate_FieldRename_IsRediscoveredAsError_AndFixPassesAgain()
        {
            var node = Numeric("rename-node", "speed", 0, 1, 0f, 1f);
            Track(node);
            Assert.That(NumericErrors(_asset, Target), Is.Empty);

            node.fieldName = "speedRenamed";
            var afterRename = ActValidator.Validate(_asset, Target);
            Assert.That(afterRename.Any(p => p.IsError && p.NodeId == "rename-node" && p.Message.Contains("speedRenamed") &&
                                             p.Message.Contains("字段")), Is.True, DescribeProblems(afterRename));

            node.fieldName = "speed";
            Assert.That(NumericErrors(_asset, Target), Is.Empty, "Fixing the field name makes validation pass again.");
        }

        [Test]
        public void Play_ValidationError_DisablesOnlyBadNode_AndSucceedsAfterFix()
        {
            var bad = Numeric("bad-node", "speedRenamed", 0, 10, 0f, 1f);
            Track(bad);

            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "节点局部校验 Error 只禁用该节点，不阻塞整条。");
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                 p.NodeId == "bad-node" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                                 p.Message.Contains("speedRenamed")), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);

            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "坏节点被跳过，时间线仍按 Duration 推进。");
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(_target.speed, Is.EqualTo(1f), "被禁用节点不得写入任何目标字段。");

            bad.fieldName = "speed";
            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Runner.Tick(0.5f);
            Assert.That(_target.speed, Is.EqualTo(5f).Within(1e-4f));
            Runner.Stop();
            Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f), "Stop restores the baseline for a Restore node.");
        }

        // ---------------------------------------------------------------- 求值

        [Test]
        public void Evaluate_Float_Linear_Overshoot_Downward_AndConstant()
        {
            // Linear from 10→20 on [1,3): half-open boundaries, u = clamp01((t-1)/2).
            Track(Numeric("linear", "speed", 10, 20, 1f, 2f));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f), "Before start the baseline is untouched.");
                playback.Advance(0.5f); // t=1.0, u=0
                Assert.That(_target.speed, Is.EqualTo(10f).Within(1e-4f));
                playback.Advance(0.5f); // u=0.25
                Assert.That(_target.speed, Is.EqualTo(12.5f).Within(1e-4f));
                playback.Advance(0.5f); // u=0.5
                Assert.That(_target.speed, Is.EqualTo(15f).Within(1e-4f));
                playback.Advance(0.5f); // u=0.75
                Assert.That(_target.speed, Is.EqualTo(17.5f).Within(1e-4f));
                playback.Advance(0.4f); // t=2.9, u=0.95
                Assert.That(_target.speed, Is.EqualTo(19.5f).Within(1e-4f));
                playback.Advance(0.1f); // t=3.0 end: u=1 settles, then Restore → baseline
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));
            }

            // Overshoot curve: at u=0.5 the curve value is 1.5 → 10 + (20-10)*1.5 = 25 (above the end value).
            _target.ResetValues();
            _asset.tracks.Clear();
            var overshoot = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.5f, 1.5f), new Keyframe(1f, 1f));
            Track(Numeric("overshoot", "speed", 10, 20, 0f, 1f, curve: overshoot));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(25f).Within(1e-4f), "y overshoot above 1 must be allowed and applied.");
                playback.Advance(0.25f); // u=0.75: curve between 1.5@0.5 and 1@1.0 → still above 1; verify against curve itself only at keys.
                Assert.That(_target.speed, Is.GreaterThan(20f), "Overshoot segment keeps the value above the end value.");
                playback.Advance(0.25f);
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f), "End restores the baseline.");
            }

            // Constant: from == to → same value regardless of u.
            _target.ResetValues();
            _asset.tracks.Clear();
            Track(Numeric("constant", "speed", 7, 7, 0f, 1f));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.25f);
                Assert.That(_target.speed, Is.EqualTo(7f).Within(1e-4f));
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(7f).Within(1e-4f));
                playback.Advance(0.25f);
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));
            }

            // Downward interpolation.
            _target.ResetValues();
            _asset.tracks.Clear();
            Track(Numeric("down", "speed", 10, 0, 0f, 1f));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.25f);
                Assert.That(_target.speed, Is.EqualTo(7.5f).Within(1e-4f));
                playback.Advance(0.25f);
                Assert.That(_target.speed, Is.EqualTo(5f).Within(1e-4f));
            }
        }

        [Test]
        public void Evaluate_Double_PrivateSerializeField_AndInheritedFields()
        {
            Track(Numeric("ratio", "ratio", 0, 1.5, 0f, 1f));
            Track(Numeric("hidden", "_hidden", 2, 10, 0f, 1f));
            Track(Numeric("hidden-double", "_hiddenDouble", 0.5, 1.5, 0f, 1f));
            Track(Numeric("inherited-public", "inheritedPublic", 2.5, 4.5, 0f, 1f, declaringType: typeof(ActNumericTestBase).FullName));
            Track(Numeric("inherited-private", "_inheritedInt", 10, 20, 0f, 1f, declaringType: typeof(ActNumericTestBase).FullName));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.6f);
                Assert.That(_target.ratio, Is.EqualTo(0.9).Within(1e-6), "double channel is stored and written as double (curve samples are float).");
                Assert.That(_target.Hidden, Is.EqualTo(6.8f).Within(1e-4f), "private [SerializeField] float field is written.");
                Assert.That(_target.HiddenDouble, Is.EqualTo(1.1).Within(1e-6), "private [SerializeField] double field is written.");
                Assert.That(_target.inheritedPublic, Is.EqualTo(3.7f).Within(1e-4f), "inherited public field is written.");
                Assert.That(_target.InheritedInt, Is.EqualTo(16), "inherited private [SerializeField] int field is written.");
                Assert.That(_target.speed, Is.EqualTo(1f), "Untouched channels keep their values.");
                Assert.That(_target.count, Is.EqualTo(3), "Untouched channels keep their values.");

                playback.Advance(0.4f);
                Assert.That(_target.ratio, Is.EqualTo(0.25).Within(1e-9), "End restores the original double baseline.");
                Assert.That(_target.Hidden, Is.EqualTo(5f).Within(1e-4f));
                Assert.That(_target.HiddenDouble, Is.EqualTo(0.5).Within(1e-9));
                Assert.That(_target.inheritedPublic, Is.EqualTo(2.5f).Within(1e-4f));
                Assert.That(_target.InheritedInt, Is.EqualTo(10));
            }
        }

        [Test]
        public void Evaluate_Int_RoundsHalfAwayFromZero_OnlyAtFinalWrite()
        {
            var cases = new (double from, double to, float time, int expected)[]
            {
                (0, 1, 0.5f, 1),      // +0.5 → 1
                (0, -1, 0.5f, -1),    // -0.5 → -1
                (-3, 0, 0.5f, -2),    // -1.5 → -2
                (2, 4, 0.25f, 3),     // 2.5 → 3
                (4, 5, 0.5f, 5),      // 4.5 → 5
                (-4, -5, 0.5f, -5),   // -4.5 → -5
                (0, 7, 0.5f, 4),      // 3.5 → 4
                (0, 3, 0.5f, 2),      // 1.5 → 2
                (0, 2, 0.2499f, 0),   // 0.4998 → 0
                (0, 2, 0.2501f, 1),   // 0.5002 → 1
                (0, 2, 0.7499f, 1),   // 1.4998 → 1
                (0, 2, 0.7501f, 2)    // 1.5002 → 2
            };

            foreach (var testCase in cases)
            {
                _target.count = 3;
                _asset.tracks.Clear();
                Track(Numeric("int-case", "count", testCase.from, testCase.to, 0f, 1f));
                using (var playback = StartPlayback())
                {
                    playback.Advance(testCase.time);
                    Assert.That(_target.count, Is.EqualTo(testCase.expected),
                        "from=" + testCase.from + " to=" + testCase.to + " t=" + testCase.time +
                        " → double=" + (testCase.from + (testCase.to - testCase.from) * testCase.time));
                }

                Assert.That(_target.count, Is.EqualTo(3), "End restores the original int baseline.");
            }

            // Midpoint at the end value (u=1, Keep) rounds away from zero too.
            _target.count = 0;
            _asset.tracks.Clear();
            Track(Numeric("int-end", "count", 0, 1, 0f, 1f, end: ActNumericEndBehavior.Keep));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.count, Is.EqualTo(1), "0.5 → 1 at u=0.5.");
                playback.Advance(0.5f);
                Assert.That(_target.count, Is.EqualTo(1), "u=1 final 1.0 → 1, kept.");
            }

            // Keep at an exact midpoint end: 0→1 over 1s reaches 0.5 at u=0.5 but at u=1 reaches 1; use 0→1.0 with length 2 → at end 1.
            // Instead verify the final-write rule with Add contributions feeding an int channel: 1 + 0.4 + 0.4 = 1.8 → 2 (rounded once).
            _target.count = 1;
            _asset.tracks.Clear();
            Track(Numeric("add-a", "count", 0.4, 0.4, 0f, 2f, blend: ActNumericBlendMode.Add));
            Track(Numeric("add-b", "count", 0.4, 0.4, 0f, 2f, blend: ActNumericBlendMode.Add));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.count, Is.EqualTo(2), "1 + 0.4 + 0.4 = 1.8 → 2 (each contribution is not rounded separately).");
            }

            _target.count = -1;
            _asset.tracks.Clear();
            Track(Numeric("neg-a", "count", -0.4, -0.4, 0f, 1f, blend: ActNumericBlendMode.Add));
            Track(Numeric("neg-b", "count", -0.4, -0.4, 0f, 1f, blend: ActNumericBlendMode.Add));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.count, Is.EqualTo(-2), "-1 + (-0.4) + (-0.4) = -1.8 → -2.");
            }

            _target.count = 2;
            _asset.tracks.Clear();
            Track(Numeric("mul", "count", 1.5, 1.5, 0f, 1f, blend: ActNumericBlendMode.Multiply));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.count, Is.EqualTo(3), "2 * 1.5 = 3.");
            }
        }

        // ---------------------------------------------------------------- 结束行为 + 边界结算

        [Test]
        public void EndBehavior_Restore_And_Keep_AtExactEndAndWithBigStep()
        {
            // Restore: at t=end (2.0) the node has exited; the field is back to baseline.
            Track(Numeric("restore", "speed", 4, 8, 1f, 1f, end: ActNumericEndBehavior.Restore));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));
                playback.Advance(0.5f); // t=1.0 enter → u=0 → 4
                Assert.That(_target.speed, Is.EqualTo(4f).Within(1e-4f));
                playback.Advance(0.999f); // t=1.999 → ~7.996
                Assert.That(_target.speed, Is.EqualTo(7.996f).Within(1e-3f));
                playback.Advance(0.001f); // t=2.0 end: settle u=1 then Restore → baseline 1
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f), "Half-open interval: at end the node is gone and Restore returns baseline.");
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));
            }

            // Restore with a large step crossing the whole node: no residue.
            _target.ResetValues();
            _asset.tracks.Clear();
            Track(Numeric("restore-big", "speed", 4, 8, 1f, 1f, end: ActNumericEndBehavior.Restore));
            using (var playback = StartPlayback())
            {
                playback.Advance(5f);
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(playback.Time, Is.EqualTo(2f).Within(1e-5f));
            }

            // Keep: at t=end (2.0) u=1 settles and the terminal value stays latched.
            _target.ResetValues();
            _asset.tracks.Clear();
            Track(Numeric("keep", "speed", 4, 8, 1f, 1f, end: ActNumericEndBehavior.Keep));
            using (var playback = StartPlayback())
            {
                playback.Advance(1f); // t=1.0 enter → 4
                Assert.That(_target.speed, Is.EqualTo(4f).Within(1e-4f));
                playback.Advance(0.5f); // t=1.5 → 6
                Assert.That(_target.speed, Is.EqualTo(6f).Within(1e-4f));
                playback.Advance(0.5f); // t=2.0 end: u=1 → 8, latched
                Assert.That(_target.speed, Is.EqualTo(8f).Within(1e-4f), "Keep holds the u=1 terminal value after the interval ends.");
                playback.Advance(0.75f); // t=2.75: still latched
                Assert.That(_target.speed, Is.EqualTo(8f).Within(1e-4f));
            }

            Assert.That(_target.speed, Is.EqualTo(8f).Within(1e-4f), "Session end clears the latch but does not undo the kept field value.");

            // Keep with a large step: same u=1 terminal value.
            _target.ResetValues();
            _asset.tracks.Clear();
            Track(Numeric("keep-big", "speed", 4, 8, 1f, 1f, end: ActNumericEndBehavior.Keep));
            using (var playback = StartPlayback())
            {
                playback.Advance(5f);
                Assert.That(_target.speed, Is.EqualTo(8f).Within(1e-4f), "Large step crossing end still settles u=1 for Keep.");
            }

            // Runner natural completion: Keep value remains after completion.
            _target.ResetValues();
            _asset.tracks.Clear();
            Track(Numeric("keep-natural", "speed", 0, 10, 0f, 1f, end: ActNumericEndBehavior.Keep));
            PlayRunner();
            Runner.Tick(0.25f);
            Assert.That(_target.speed, Is.EqualTo(2.5f).Within(1e-4f));
            Runner.Tick(0.75f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(_target.speed, Is.EqualTo(10f).Within(1e-4f), "Natural completion settles u=1 and keeps it.");
            Runner.Stop();
            Assert.That(_target.speed, Is.EqualTo(10f).Within(1e-4f));
        }

        [Test]
        public void Channels_ReturnToBaselineOnce_ThenStopBeingWritten_WhileOtherChannelsKeepUpdating()
        {
            // speed [0,1) Restore; count [0,2) Restore; baseline speed=1, count=3.
            Track(Numeric("speed-node", "speed", 5, 9, 0f, 1f));
            Track(Numeric("count-node", "count", 3, 13, 0f, 2f));
            using (var playback = StartPlayback())
            {
                ActNumericMixer.DiagnosticTargetWrites = 0;
                playback.Advance(0.5f); // both channels active → 2 writes
                Assert.That(_target.speed, Is.EqualTo(7f).Within(1e-4f));
                Assert.That(_target.count, Is.EqualTo(6), "count: 3 + 10 * 0.25 = 5.5 → 6 (midpoint away from zero).");
                Assert.That(ActNumericMixer.DiagnosticTargetWrites, Is.EqualTo(2), "Two active channels → one write each.");

                ActNumericMixer.DiagnosticTargetWrites = 0;
                playback.Advance(1.0f); // t=1.5: speed ended & restored → 1 write for speed (baseline) + 1 for count
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(_target.count, Is.EqualTo(11));
                Assert.That(ActNumericMixer.DiagnosticTargetWrites, Is.EqualTo(4),
                    "Crossing speed's end@1.0: boundary flush writes u=1 for both channels (2 writes: speed=9, count=8); " +
                    "target flush at t=1.5 writes speed back to baseline and count at 1.5 (2 more writes).");

                ActNumericMixer.DiagnosticTargetWrites = 0;
                playback.Advance(0.25f); // t=1.75: only count is touched → exactly 1 write
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(_target.count, Is.EqualTo(12));
                Assert.That(ActNumericMixer.DiagnosticTargetWrites, Is.EqualTo(1),
                    "A channel already back at baseline is not rewritten every tick.");

                ActNumericMixer.DiagnosticTargetWrites = 0;
                playback.Advance(0.25f); // t=2.0: count ends → written once back to baseline (3)
                Assert.That(_target.count, Is.EqualTo(3));
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(ActNumericMixer.DiagnosticTargetWrites, Is.EqualTo(1));

                ActNumericMixer.DiagnosticTargetWrites = 0;
                playback.Advance(0.25f); // t=2.25: no contributions, nothing dirty → 0 writes
                Assert.That(_target.count, Is.EqualTo(3));
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(ActNumericMixer.DiagnosticTargetWrites, Is.EqualTo(0),
                    "After every channel is back at baseline, idle ticks perform no target writes.");
            }
        }

        [Test]
        public void Boundary_FlushesUOneBeforeExit_ThenBaselineOrKeepLatch()
        {
            // Track 0 numeric (mixer pass registered first), track 1 observer pass registered after → sees final writes.
            Track(Numeric("a", "speed", 4, 8, 1f, 1f, end: ActNumericEndBehavior.Restore));
            var observer = new NumericObserverNode { id = "obs", start = 0f, length = 3f, observeField = "speed" };
            Track(observer);

            using (var playback = StartPlayback())
            {
                playback.Advance(1.5f); // boundary at 1.0 (before enter: baseline), target 1.5 → 6
                Assert.That(JoinSamples(observer.Samples), Is.EqualTo("1|1;1.5|6"), "Flushes before start/at target write composed values.");
                observer.Samples.Clear();
                playback.Advance(1.0f); // target 2.5: intermediate boundary at 2.0 must first settle u=1 (8), then exit, then final baseline
                Assert.That(JoinSamples(observer.Samples), Is.EqualTo("2|8;2.5|1"),
                    "Crossing end: u=1 composed value is written at the boundary before exit; after Restore the final target is baseline.");
            }

            // Same boundary crossing in one big step gives the same boundary settlement order.
            _target.ResetValues();
            _asset.tracks.Clear();
            Track(Numeric("a", "speed", 4, 8, 1f, 1f, end: ActNumericEndBehavior.Restore));
            var bigObserver = new NumericObserverNode { id = "obs", start = 0f, length = 3f, observeField = "speed" };
            Track(bigObserver);
            using (var playback = StartPlayback())
            {
                playback.Advance(2.5f);
                Assert.That(JoinSamples(bigObserver.Samples), Is.EqualTo("1|1;2|8;2.5|1"),
                    "Big step processes start@1, then at end@2 settles u=1 before exit, then target baseline.");
            }

            // Keep: the boundary flush sees u=1 with the node active; after exit the latch yields the same value at target.
            _target.ResetValues();
            _asset.tracks.Clear();
            Track(Numeric("a", "speed", 4, 8, 1f, 1f, end: ActNumericEndBehavior.Keep));
            var keepObserver = new NumericObserverNode { id = "obs", start = 0f, length = 3f, observeField = "speed" };
            Track(keepObserver);
            using (var playback = StartPlayback())
            {
                playback.Advance(1.5f);
                keepObserver.Samples.Clear();
                playback.Advance(1.0f);
                Assert.That(JoinSamples(keepObserver.Samples), Is.EqualTo("2|8;2.5|8"));
                keepObserver.Samples.Clear();
                playback.Advance(0.5f); // target 3.0 = observer end: value stays latched 8
                Assert.That(JoinSamples(keepObserver.Samples), Is.EqualTo("3|8"));
                Assert.That(_target.speed, Is.EqualTo(8f).Within(1e-4f));
            }
        }

        [Test]
        public void Stop_MidInterval_RestoreRemoves_KeepKeepsCurrentValue()
        {
            // Restore: Stop mid-interval → baseline.
            Track(Numeric("restore", "speed", 0, 10, 0f, 2f, end: ActNumericEndBehavior.Restore));
            PlayRunner();
            Runner.Tick(0.5f);
            Assert.That(_target.speed, Is.EqualTo(2.5f).Within(1e-4f));
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f), "Restore on Stop removes the contribution and returns baseline.");

            // Keep: Stop mid-interval → keeps the current (u at stop) value, not the terminal value.
            _target.ResetValues();
            _asset.tracks.Clear();
            Track(Numeric("keep", "speed", 0, 10, 0f, 2f, end: ActNumericEndBehavior.Keep));
            PlayRunner();
            Runner.Tick(1.0f); // u=0.5 → 5
            Assert.That(_target.speed, Is.EqualTo(5f).Within(1e-4f));
            Runner.Stop();
            Assert.That(_target.speed, Is.EqualTo(5f).Within(1e-4f), "Keep on Stop retains the current value (5 at u=0.5), not the terminal 10.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));

            // Keep + Restore mix on Stop: Keep latches its current value, Restore contribution is removed.
            _target.ResetValues();
            _target.speed = 5f;
            _asset.tracks.Clear();
            Track(Numeric("keep-add", "speed", 10, 10, 0f, 4f, blend: ActNumericBlendMode.Add, end: ActNumericEndBehavior.Keep));
            Track(Numeric("restore-add", "speed", 2, 2, 0f, 4f, blend: ActNumericBlendMode.Add, end: ActNumericEndBehavior.Restore));
            PlayRunner();
            Runner.Tick(0.5f);
            Assert.That(_target.speed, Is.EqualTo(17f).Within(1e-4f), "5 + 10 + 2.");
            Runner.Stop();
            Assert.That(_target.speed, Is.EqualTo(15f).Within(1e-4f), "Stop: Keep current contribution (10) stays, Restore (2) is removed.");

            // Next session captures the current field value (15) as its new baseline; old latch is gone.
            PlayRunner();
            Runner.Tick(0.5f);
            Assert.That(_target.speed, Is.EqualTo(27f).Within(1e-4f), "New session baseline 15 + 10 + 2; no accumulation from prior latch.");
            Runner.Stop();
            Assert.That(_target.speed, Is.EqualTo(25f).Within(1e-4f));
        }

        // ---------------------------------------------------------------- 混合

        [Test]
        public void Blend_OverrideAddMultiply_FixedOrder_HandCalculated()
        {
            // Baseline 2. Order by track: Override 10 → +3 → *2 → +1 = 27.
            _target.speed = 2f;
            Track(Numeric("override", "speed", 10, 10, 0f, 4f));
            Track(Numeric("add-a", "speed", 3, 3, 0f, 4f, blend: ActNumericBlendMode.Add));
            Track(Numeric("multiply", "speed", 2, 2, 0f, 4f, blend: ActNumericBlendMode.Multiply));
            Track(Numeric("add-b", "speed", 1, 1, 0f, 4f, blend: ActNumericBlendMode.Add));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(27f).Within(1e-4f), "((2 override→10) + 3) * 2 + 1 = 27.");
                playback.Advance(4f);
                Assert.That(_target.speed, Is.EqualTo(2f).Within(1e-4f), "After all Restore nodes exit, the baseline is restored.");
            }

            // Different track order: Multiply 2 → Override 10 → +3 → +1 = 14.
            _target.speed = 2f;
            _asset.tracks.Clear();
            Track(Numeric("multiply", "speed", 2, 2, 0f, 4f, blend: ActNumericBlendMode.Multiply));
            Track(Numeric("override", "speed", 10, 10, 0f, 4f));
            Track(Numeric("add-a", "speed", 3, 3, 0f, 4f, blend: ActNumericBlendMode.Add));
            Track(Numeric("add-b", "speed", 1, 1, 0f, 4f, blend: ActNumericBlendMode.Add));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(14f).Within(1e-4f), "((2 * 2) → override 10) + 3 + 1 = 14.");
            }

            // Interpolating nodes with hand-calculated values at u=0.25, baseline 4:
            //   +3, *2.5, override 12.5, +2  →  ((4 + 3) * 2.5 → 12.5) + 2 = 14.5
            _target.speed = 4f;
            _asset.tracks.Clear();
            Track(Numeric("add-interp", "speed", 2, 6, 0f, 1f, blend: ActNumericBlendMode.Add));
            Track(Numeric("mul-interp", "speed", 2, 4, 0f, 1f, blend: ActNumericBlendMode.Multiply));
            Track(Numeric("override-interp", "speed", 10, 20, 0f, 1f));
            Track(Numeric("add-interp-2", "speed", 0, 8, 0f, 1f, blend: ActNumericBlendMode.Add));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.25f);
                Assert.That(_target.speed, Is.EqualTo(14.5f).Within(1e-4f), "Hand-calculated 14.5 from four interpolating nodes.");
                playback.Advance(0.25f);
                // u=0.5: base 4 + 4 = 8; *3 = 24; override 15 → 15; +4 = 19.
                Assert.That(_target.speed, Is.EqualTo(19f).Within(1e-4f), "Hand-calculated 19 at u=0.5.");
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(4f).Within(1e-4f), "All Restore → baseline 4.");
            }
        }

        [Test]
        public void Blend_OverrideOrder_FollowsTrackIndexAscending()
        {
            _target.speed = 2f;
            Track(Numeric("t0", "speed", 10, 10, 0f, 4f));
            Track(Numeric("t1", "speed", 20, 20, 0f, 4f));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(20f).Within(1e-4f), "Track 1's Override is applied after track 0's.");
            }

            _target.speed = 2f;
            _asset.tracks.Clear();
            Track(Numeric("t0", "speed", 20, 20, 0f, 4f));
            Track(Numeric("t1", "speed", 10, 10, 0f, 4f));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(10f).Within(1e-4f), "Swapping tracks swaps which Override wins.");
            }
        }

        [Test]
        public void Blend_KeepLatch_StaysInCanonicalPosition_AndRestoreRecomputes()
        {
            // Keep latch position: A (track 0, [0,1), Override 10, Keep) then B (track 0, [1,2), Add 2).
            // At t=1.5: A latched at 10 is applied BEFORE B's +2 → 12. (Removing A's latch → 2; applying it after B → 10.)
            Track(Numeric("a", "speed", 10, 10, 0f, 1f, end: ActNumericEndBehavior.Keep),
                Numeric("b", "speed", 2, 2, 1f, 1f, blend: ActNumericBlendMode.Add));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(10f).Within(1e-4f));
                playback.Advance(1f); // t=1.5
                Assert.That(_target.speed, Is.EqualTo(12f).Within(1e-4f),
                    "Keep latch stays in canonical position before the later node: 10 + 2 = 12.");
                playback.Advance(0.5f); // t=2.0: B ends, Restore → only A's latch remains
                Assert.That(_target.speed, Is.EqualTo(10f).Within(1e-4f), "After B restores, A's Keep latch (Override 10) still applies.");
            }

            // Latch across tracks + Restore recomputation:
            // baseline 5; A [0,1) Keep Add 10; B [0,4) Add 5.
            _target.speed = 5f;
            _asset.tracks.Clear();
            Track(Numeric("keep-add", "speed", 10, 10, 0f, 1f, blend: ActNumericBlendMode.Add, end: ActNumericEndBehavior.Keep));
            Track(Numeric("restore-add", "speed", 5, 5, 0f, 4f, blend: ActNumericBlendMode.Add));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(20f).Within(1e-4f), "5 + 10 + 5.");
                playback.Advance(1f); // t=1.5: A exited (Keep). 5 + 10(latch) + 5 = 20.
                Assert.That(_target.speed, Is.EqualTo(20f).Within(1e-4f), "After A ends its latch still contributes +10.");
                playback.Advance(2.5f); // t=4.0: B ends Restore → baseline 5 + latch 10 = 15
                Assert.That(_target.speed, Is.EqualTo(15f).Within(1e-4f), "B removed by Restore; Keep latch remains: 5 + 10 = 15.");
                playback.Advance(0.5f); // t=4.5
                Assert.That(_target.speed, Is.EqualTo(15f).Within(1e-4f));
            }

            // Restore recompute with Multiply/Add order: baseline 3; A [0,1) Add 5; B [0,4) Multiply 2.
            // During: (3 + 5) * 2 = 16. A exits → 3 * 2 = 6. B exits → 3.
            _target.ResetValues();
            _target.speed = 3f;
            _asset.tracks.Clear();
            Track(Numeric("restore-a", "speed", 5, 5, 0f, 1f, blend: ActNumericBlendMode.Add));
            Track(Numeric("mul-b", "speed", 2, 2, 0f, 4f, blend: ActNumericBlendMode.Multiply));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(16f).Within(1e-4f), "(3 + 5) * 2 = 16.");
                playback.Advance(1f); // t=1.5: A exited Restore
                Assert.That(_target.speed, Is.EqualTo(6f).Within(1e-4f), "A removed → 3 * 2 = 6.");
                playback.Advance(2.5f); // t=4.0: B exited Restore
                Assert.That(_target.speed, Is.EqualTo(3f).Within(1e-4f), "B removed → baseline 3.");
            }
        }

        [Test]
        public void Blend_KeepAtEndWithFollowingOverride_KeepsCanonicalPosition()
        {
            // A on track 0 [0,1) Keep Override 10; B on track 1 [1,2) Override 100.
            // At t=1.5: A latched first (10), then B overrides → 100. If latch were dropped → 100 too;
            // add C track 2 [0,4) Add 1: order A(latch 10) → B(override 100) → C(+1) = 101.
            // Without A's latch: baseline 1 → B 100 → C +1 = 101 (same); so use B as Add instead:
            // A Keep Override 10; B track 1 [1,2) Add 3; C track 2 [0,4) Multiply 2:
            // order: baseline 1 → A override 10 → B +3 = 13 → C *2 = 26. Without A: (1+3)*2 = 8. If A last: (1+3)*2=8 → override 10.
            Track(Numeric("keep-a", "speed", 10, 10, 0f, 1f, end: ActNumericEndBehavior.Keep));
            Track(Numeric("add-b", "speed", 3, 3, 1f, 1f, blend: ActNumericBlendMode.Add));
            Track(Numeric("mul-c", "speed", 2, 2, 0f, 4f, blend: ActNumericBlendMode.Multiply));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(20f).Within(1e-4f), "baseline 1 → override 10 → *2 = 20.");
                playback.Advance(1f); // t=1.5
                Assert.That(_target.speed, Is.EqualTo(26f).Within(1e-4f),
                    "Latched A (override 10, track 0) → B (+3, track 1) → C (*2, track 2) = 26; latch keeps its canonical position.");
            }
        }

        [Test]
        public void CanonicalOrder_IsStartAscendingWithinTrack_NotTrackListOrder()
        {
            // Same track list holds the later node first: both [0,1) Keep Add 10 and [1,2) Add 3.
            // Canonical order is start asc → the latched A (start 0) applies before B (start 1), regardless of list order.
            // baseline 1 → A (1+10=11) latched → B (+3) = 14. List order would give 1 → B(+3)=4 → A latch=14 (same here),
            // so use B=Multiply(2): canonical → (1+10)*2 = 22; list order → (1*2)=2 → A latch override→10. Distinguishes.
            _target.speed = 1f;
            var later = Numeric("b-multiply", "speed", 2, 2, 1f, 1f, blend: ActNumericBlendMode.Multiply);
            var earlier = Numeric("a-keep-add", "speed", 10, 10, 0f, 1f, blend: ActNumericBlendMode.Add, end: ActNumericEndBehavior.Keep);
            Track(later, earlier); // deliberately reversed list order: later start first
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(11f).Within(1e-4f), "Round 1 t=0.5: baseline 1 + A 10 = 11.");
                playback.Advance(1f); // t=1.5: A exited (Keep latch), B active.
                Assert.That(_target.speed, Is.EqualTo(22f).Within(1e-4f),
                    "Canonical order is start asc (A@0 before B@1) even when the track list stores B first: (1 + 10) * 2 = 22.");
            }

            // Same check with id tie-break at equal start across tracks: track index wins over id.
            _target.speed = 1f;
            _asset.tracks.Clear();
            Track(Numeric("zzz-on-track-0", "speed", 100, 100, 0f, 2f));
            Track(Numeric("aaa-on-track-1", "speed", 200, 200, 0f, 2f));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(200f).Within(1e-4f), "Track index ascending wins: track 1's Override is applied last.");
            }
        }

        // ---------------------------------------------------------------- 循环 / Seek / 会话

        [Test]
        public void Loop_RestartsFromSessionBaseline_KeepDoesNotAccumulate()
        {
            _target.speed = 5f;
            // A [0,1) Keep Add 10; B [0,2) Add 2. Round duration 2. Order A then B.
            Track(Numeric("keep-a", "speed", 10, 10, 0f, 1f, blend: ActNumericBlendMode.Add, end: ActNumericEndBehavior.Keep));
            Track(Numeric("add-b", "speed", 2, 2, 0f, 2f, blend: ActNumericBlendMode.Add));
            Runner.Loop = true;
            PlayRunner();

            Runner.Tick(0.5f); // round 1 t=0.5: 5 + 10 + 2 = 17
            Assert.That(_target.speed, Is.EqualTo(17f).Within(1e-4f));
            Runner.Tick(1.0f); // t=1.5: A latched 10, B active: 17
            Assert.That(_target.speed, Is.EqualTo(17f).Within(1e-4f));
            Runner.Tick(0.5f); // t=2.0 = end of round 1 → rewind to 0, baseline 5
            Assert.That(Runner.CurrentTime, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(_target.speed, Is.EqualTo(5f).Within(1e-4f), "A new loop round starts from the session baseline, not from the latched total.");
            Runner.Tick(0.5f); // round 2 t=0.5: 17 again, not 27
            Assert.That(_target.speed, Is.EqualTo(17f).Within(1e-4f), "Round 2 does not accumulate the previous round's Keep latch.");
            Runner.Tick(1.0f); // t=1.5
            Assert.That(_target.speed, Is.EqualTo(17f).Within(1e-4f));
            Runner.Tick(0.4f); // round 2 t=1.9: 5 + 10 + 2 = 17
            Assert.That(_target.speed, Is.EqualTo(17f).Within(1e-4f));
            Runner.Tick(0.1f); // round 2 ends → rewind
            Assert.That(Runner.CurrentTime, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(_target.speed, Is.EqualTo(5f).Within(1e-4f), "Each loop round resets to the baseline.");

            // Stop mid-round 2: Keep node still active (current value 10) → retained; Restore B removed.
            Runner.Tick(0.6f); // round 3 t=0.6: 17
            Assert.That(_target.speed, Is.EqualTo(17f).Within(1e-4f));
            Runner.Stop();
            Assert.That(_target.speed, Is.EqualTo(15f).Within(1e-4f), "Stop: active Keep node retains its current contribution (10); Restore node removed (2).");
        }

        [Test]
        public void Seek_MatchesForwardPlayback_IncludingKeepPrefix_AndResetsOnBackward()
        {
            // baseline 5; A [0,1) Keep Add 10; B [0,2) Add 0→4; C [2,3) Override 100.
            _target.speed = 5f;
            Track(Numeric("keep-a", "speed", 10, 10, 0f, 1f, blend: ActNumericBlendMode.Add, end: ActNumericEndBehavior.Keep));
            Track(Numeric("add-b", "speed", 0, 4, 0f, 2f, blend: ActNumericBlendMode.Add));
            Track(Numeric("override-c", "speed", 100, 100, 2f, 1f));

            // Forward reference values.
            var forward = new Dictionary<float, float>();
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                forward[0.5f] = _target.speed; // 5+10+1 = 16
                playback.Advance(0.5f);
                forward[1.0f] = _target.speed; // 5+10+2 = 17
                playback.Advance(0.5f);
                forward[1.5f] = _target.speed; // 5+10+3 = 18
                playback.Advance(0.5f);
                forward[2.0f] = _target.speed; // C override 100
                playback.Advance(0.5f);
                forward[2.5f] = _target.speed; // 100
                playback.Advance(0.5f);
                forward[3.0f] = _target.speed; // C ended; baseline 5 + A latch 10 = 15
            }

            Assert.That(forward[0.5f], Is.EqualTo(16f).Within(1e-4f));
            Assert.That(forward[1.0f], Is.EqualTo(17f).Within(1e-4f));
            Assert.That(forward[1.5f], Is.EqualTo(18f).Within(1e-4f));
            Assert.That(forward[2.0f], Is.EqualTo(100f).Within(1e-4f));
            Assert.That(forward[2.5f], Is.EqualTo(100f).Within(1e-4f));
            Assert.That(forward[3.0f], Is.EqualTo(15f).Within(1e-4f));

            // Fresh session: Seek to each time (forward, backward, at end, to 0) must match the forward playback.
            _target.speed = 5f;
            using (var playback = StartPlayback())
            {
                foreach (var time in new[] { 2.5f, 1.5f, 0.5f, 3.0f, 2.0f, 1.0f, 0.5f, 0f, 1.5f, 2.5f })
                {
                    Assert.That(playback.Seek(time), Is.True);
                    // Seek(0) enters nodes starting at 0 (same as the first forward evaluation at t=0): 5 + 10 + 0 = 15.
                    var expected = time == 0f ? 15f : forward[time];
                    Assert.That(_target.speed, Is.EqualTo(expected).Within(1e-4f),
                        "Seek(" + time + ") must equal forward playback (expected " + expected + ").");
                }
            }

            // Runner.Seek while Playing/Paused keeps the state and matches forward values too.
            _target.speed = 5f;
            PlayRunner();
            Runner.Tick(0.25f);
            Assert.That(Runner.Seek(1.5f), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(_target.speed, Is.EqualTo(18f).Within(1e-4f));
            Runner.Pause();
            Assert.That(Runner.Seek(2.5f), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Paused));
            Assert.That(_target.speed, Is.EqualTo(100f).Within(1e-4f));
            Assert.That(Runner.Seek(0.5f), Is.True);
            Assert.That(_target.speed, Is.EqualTo(16f).Within(1e-4f));
            Runner.Stop();
            Assert.That(_target.speed, Is.EqualTo(15f).Within(1e-4f),
                "Stop after Seek(0.5): A is active Keep → retains its current +10; B is Restore → removed; baseline 5 + 10 = 15.");
        }

        [Test]
        public void Channels_AreIsolatedByComponentInstanceAndDeclaredField()
        {
            // speed, ratio, count and _hidden are independent channels: blending on one never affects another.
            Track(Numeric("speed-node", "speed", 10, 10, 0f, 2f));
            Track(Numeric("ratio-add", "ratio", 1, 1, 0f, 2f, blend: ActNumericBlendMode.Add));
            Track(Numeric("count-mul", "count", 2, 2, 0f, 2f, blend: ActNumericBlendMode.Multiply));
            Track(Numeric("hidden-add", "_hidden", 1.5, 1.5, 0f, 2f, blend: ActNumericBlendMode.Add));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(10f).Within(1e-4f));
                Assert.That(_target.ratio, Is.EqualTo(1.25).Within(1e-9));
                Assert.That(_target.count, Is.EqualTo(6));
                Assert.That(_target.Hidden, Is.EqualTo(6.5f).Within(1e-4f));
                Assert.That(_target.inheritedPublic, Is.EqualTo(2.5f));
            }

            // The channel is the resolved component instance: a second component of the same type on the same
            // GameObject is NOT targeted (GetComponent resolves the first instance deterministically).
            var second = Target.AddComponent<ActNumericTestTarget>();
            second.speed = 50f;
            _target.ResetValues();
            _asset.tracks.Clear();
            Track(Numeric("first-instance", "speed", 20, 20, 0f, 1f));
            using (var playback = StartPlayback())
            {
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(20f).Within(1e-4f), "The first resolved component instance is the channel.");
                Assert.That(second.speed, Is.EqualTo(50f).Within(1e-4f), "Other instances of the same type are not touched.");
                playback.Advance(0.5f);
                Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(second.speed, Is.EqualTo(50f).Within(1e-4f));
            }
        }

        [Test]
        public void EachTick_WritesFinalValueOnce_AndNodesDoNotWriteDuringTheirOwnTick()
        {
            // baseline 2. A Override 0→10, B Add 0→10, C Multiply 1→2 on [0,4); probe on track 3 reads `speed`
            // inside its own OnTick (after the numeric runtimes tick, before the channel flush).
            _target.speed = 2f;
            Track(Numeric("override", "speed", 0, 10, 0f, 4f));
            Track(Numeric("add", "speed", 0, 10, 0f, 4f, blend: ActNumericBlendMode.Add));
            Track(Numeric("multiply", "speed", 1, 2, 0f, 4f, blend: ActNumericBlendMode.Multiply));
            var probe = new NumericTickProbeNode { id = "tick-probe", start = 0f, length = 4f, observeField = "speed" };
            Track(probe);

            PlayRunner();
            ActNumericMixer.DiagnosticTargetWrites = 0;
            Runner.Tick(0.5f); // enter all; final: ((2.5 + 2.5) * 1.125) = 5.625? A=2.5, B=2.5, C=1.125 → 5.625
            var expected05 = (0 + 10 * 0.125) + (0 + 10 * 0.125);
            expected05 *= 1 + (2 - 1) * 0.125;
            Assert.That(_target.speed, Is.EqualTo(expected05).Within(1e-4f), "At t=0.5 composed value = 5.625.");
            Assert.That(ActNumericMixer.DiagnosticTargetWrites, Is.EqualTo(1),
                "One tick with three active nodes on the same channel writes the target once (final composed value).");
            Assert.That(probe.SeenInTick.Count, Is.EqualTo(1));
            Assert.That(probe.SeenInTick[0], Is.EqualTo(2d).Within(1e-6), "During node OnTick calls, no numeric node has written the target yet.");

            ActNumericMixer.DiagnosticTargetWrites = 0;
            Runner.Tick(0.25f); // steady t=0.75
            var a = 10 * 0.1875;
            var b = 10 * 0.1875;
            var c = 1 + 1 * 0.1875;
            Assert.That(_target.speed, Is.EqualTo((a + b) * c).Within(1e-4f));
            Assert.That(ActNumericMixer.DiagnosticTargetWrites, Is.EqualTo(1), "Steady tick with three active nodes still writes exactly once.");
            Assert.That(probe.SeenInTick[1], Is.EqualTo(expected05).Within(1e-5), "The probe's OnTick sees the previous frame's final value, not a partial one.");

            // Ten steady ticks: exactly ten writes, and the probe always sees the prior final value.
            ActNumericMixer.DiagnosticTargetWrites = 0;
            for (var i = 0; i < 10; i++)
            {
                var before = _target.speed;
                Runner.Tick(0.1f);
                Assert.That(probe.SeenInTick[probe.SeenInTick.Count - 1], Is.EqualTo(before).Within(1e-5),
                    "Every probe tick observes the previous frame's composed value.");
            }

            Assert.That(ActNumericMixer.DiagnosticTargetWrites, Is.EqualTo(10), "Exactly one target write per tick for the single channel.");
            Runner.Stop();
        }

        [Test]
        public void TimeStretch_DoesNotApplyToNumericNodes_SpeedOnlyScalesPlaybackTime()
        {
            // length 2: Speed=2 makes Tick(0.5) advance 1.0s → u=0.5 → 50. No natural-duration/speed rate involved.
            Track(Numeric("stretch", "speed", 0, 100, 0f, 2f));
            Runner.Speed = 2f;
            PlayRunner();
            Runner.Tick(0.5f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(_target.speed, Is.EqualTo(50f).Within(1e-4f), "Numeric nodes use u=(t-start)/length; Speed scales time, not a stretch rate.");
            Runner.Stop();
            Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));

            // Same u at a different length with Speed=1: length 4 at t=0.5 → u=0.125 → 12.5.
            Runner.Speed = 1f;
            _asset.tracks.Clear();
            Track(Numeric("longer", "speed", 0, 100, 0f, 4f));
            PlayRunner();
            Runner.Tick(0.5f);
            Assert.That(_target.speed, Is.EqualTo(12.5f).Within(1e-4f));
            Runner.Stop();
        }

        [Test]
        public void Sessions_AreIsolated_BaselineCapturedPerSession_AndNodeDataNotMutated()
        {
            _target.ResetValues();
            _target.speed = 5f;
            var keepA = Numeric("keep-a", "speed", 10, 10, 0f, 1f, blend: ActNumericBlendMode.Add, end: ActNumericEndBehavior.Keep);
            var addB = Numeric("add-b", "speed", 2, 2, 0f, 4f, blend: ActNumericBlendMode.Add);
            Track(keepA);
            Track(addB);

            var runnerGo = NewGameObject("Act05_SecondTarget");
            var secondTarget = runnerGo.AddComponent<ActNumericTestTarget>();
            secondTarget.ResetValues();
            secondTarget.speed = 100f;
            var secondRunner = runnerGo.AddComponent<ActRunner>();
            secondRunner.AutoUpdate = false;

            using var first = StartPlayback();
            using var second = ActPlayback.Compile(_asset, runnerGo, secondRunner, null);
            Assert.That(second.HasErrors, Is.False, DescribeProblems(second));
            Assert.That(second.Prepare(null), Is.True);

            first.Advance(0.5f);
            second.Advance(0.5f);
            Assert.That(_target.speed, Is.EqualTo(17f).Within(1e-4f), "5 + 10 + 2 (first target baseline captured at session start).");
            Assert.That(secondTarget.speed, Is.EqualTo(112f).Within(1e-4f), "100 + 10 + 2 (second target has its own baseline).");

            first.Advance(1f); // t=1.5: keep latched
            second.Advance(1f);
            Assert.That(_target.speed, Is.EqualTo(17f).Within(1e-4f));
            Assert.That(secondTarget.speed, Is.EqualTo(112f).Within(1e-4f));

            first.Dispose();
            Assert.That(secondTarget.speed, Is.EqualTo(112f).Within(1e-4f), "Disposing one session must not affect another.");
            second.Advance(2.5f); // t=4.0: add-b restores, keep latch remains
            Assert.That(secondTarget.speed, Is.EqualTo(110f).Within(1e-4f), "Second session: 100 + 10 = 110.");
            second.Dispose();

            // Node data remains the shared immutable Act data.
            Assert.That(keepA.componentTypeName, Is.EqualTo(typeof(ActNumericTestTarget).AssemblyQualifiedName));
            Assert.That(keepA.fieldName, Is.EqualTo("speed"));
            Assert.That(keepA.fieldDeclaringTypeName, Is.EqualTo(string.Empty));
            Assert.That(keepA.fromValue, Is.EqualTo(10.0));
            Assert.That(keepA.toValue, Is.EqualTo(10.0));
            Assert.That(keepA.blendMode, Is.EqualTo(ActNumericBlendMode.Add));
            Assert.That(keepA.endBehavior, Is.EqualTo(ActNumericEndBehavior.Keep));
            Assert.That(keepA.start, Is.EqualTo(0f));
            Assert.That(keepA.length, Is.EqualTo(1f));
            Assert.That(keepA.curve.length, Is.EqualTo(2));
            Assert.That(_asset.tracks[0].nodes[0], Is.SameAs(keepA));
            Assert.That(_asset.tracks[1].nodes[0], Is.SameAs(addB));
        }

        [Test]
        public void Validation_AllowsSameFieldOverlapAcrossTracks_ButKeepsSameTrackOverlapRule()
        {
            Track(Numeric("t0", "speed", 0, 10, 0f, 2f));
            Track(Numeric("t1", "speed", 0, 20, 0f, 2f));
            Track(Numeric("t2", "speed", 0, 30, 1f, 2f));
            Assert.That(NumericErrors(_asset, Target), Is.Empty, "Numeric nodes sharing a field across tracks are a supported blend, not a conflict.");

            _asset.tracks.Clear();
            Track(Numeric("a", "speed", 0, 10, 0f, 2f), Numeric("b", "speed", 0, 20, 1f, 2f));
            var errors = ActValidator.Validate(_asset, Target).Where(p => p.IsError).ToList();
            Assert.That(errors.Any(p => p.NodeId == "a" && p.Message.Contains("重叠")), Is.True, DescribeProblems(errors));
            Assert.That(errors.Any(p => p.NodeId == "b" && p.Message.Contains("重叠")), Is.True, DescribeProblems(errors));
        }

        [Test]
        public void SavedTypeAndFieldNames_ResolveFromFreshCaches_AsAssemblyQualifiedOrFullName()
        {
            // Assembly-qualified name (what the picker writes) resolves even after every resolver cache is cleared
            // (simulating a domain reload / fresh session where only the serialized strings remain).
            var byQualifiedName = Numeric("qualified", "speed", 0, 8, 0f, 1f);
            Assert.That(byQualifiedName.componentTypeName, Does.Contain(typeof(ActNumericTestTarget).Assembly.GetName().Name));
            Track(byQualifiedName);
            ActNumericFieldResolver.ClearCaches();
            PlayRunner();
            Runner.Tick(0.5f);
            Assert.That(_target.speed, Is.EqualTo(4f).Within(1e-4f));
            Runner.Stop();
            Assert.That(_target.speed, Is.EqualTo(1f).Within(1e-4f));

            // Plain full type name (hand-typed fallback) is also accepted and resolved across loaded assemblies.
            _asset.tracks.Clear();
            var byFullName = Numeric("full-name", "count", 3, 10, 0f, 1f);
            byFullName.componentTypeName = typeof(ActNumericTestTarget).FullName;
            byFullName.fieldDeclaringTypeName = typeof(ActNumericTestTarget).FullName;
            Track(byFullName);
            ActNumericFieldResolver.ClearCaches();
            Assert.That(NumericErrors(_asset, Target), Is.Empty, DescribeProblems(ActValidator.Validate(_asset, Target)));
            PlayRunner();
            Runner.Tick(0.5f); // count 3 + (10-3)*0.5 = 6.5 → 7
            Assert.That(_target.count, Is.EqualTo(7));
            Runner.Stop();
            Assert.That(_target.count, Is.EqualTo(3));
        }
    }
}
