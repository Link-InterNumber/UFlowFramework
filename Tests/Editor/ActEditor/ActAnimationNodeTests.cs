using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 07 动画片段节点运行时 / 校验接缝（EditMode，真实 Animator + Manual PlayableGraph）：
    ///  - 发现、默认值、GetPlaybackRate 契约；
    ///  - 校验：空 clip 路径、speedMultiplier 非法、缺 Animator（有目标时）、同目标动画区间重叠（双方定位）与拒绝播放；
    ///  - 进入接管 Animator（controller=null / enabled=true / applyRootMotion=false / AlwaysAnimate）并用 Manual PlayableGraph 采样；
    ///    非 loop 到 clip 末停末帧；loop 取模回绕；退出/Stop/自然完成恢复原 controller/enabled/applyRootMotion/cullingMode 并销毁图；
    ///  - 时长拉伸：source = t × speedMultiplier × D / L（同一局部时间 t 下 L 加倍 → 源时间与采样值减半）；speedMultiplier 与 Runner.Speed 只按定义生效；
    ///    改 length 后无需重建，下次求值即用新速率；
    ///  - Seek 任意时刻与正向推进一致，离开区间 Animator 恢复；Replay / 顺序双节点 / 双 Runner / Act Loop 回绕；
    ///  - 节点数据不被运行时写回；零长度 clip 防御；播放中 Animator 被销毁 → Error。
    /// 抽样的线性片段 x = endValue × sourceTime（D = 1s，endValue = 10 → x = 10 × sourceTime）。
    /// </summary>
    public class ActAnimationNodeTests : ActAnimationTestBase
    {
        private const string ArchitectureNote =
            "sourceTime(t) = t × speedMultiplier × D / L；同一局部时间 t（时间轴同一位置）下 L 加倍 → 源时间减半；" +
            "同一归一化进度 u=t/L 时源时间 = u × speedMultiplier × D（与 L 无关，节点末对齐 clip 末）。";

        private static string F(float value)
        {
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private static string F(double value)
        {
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private static void WriteEvidence(string fileName, string content)
        {
            TestContext.Progress.WriteLine("[ACT07 EVIDENCE] " + fileName);
            TestContext.Progress.WriteLine(content);
            try
            {
                var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                var dir = Path.Combine(projectRoot, ".scratch", "act-editor-rebuild", "evidence");
                if (Directory.Exists(dir))
                {
                    File.WriteAllText(Path.Combine(dir, fileName), content);
                }
            }
            catch (Exception exception)
            {
                TestContext.Progress.WriteLine("[ACT07 EVIDENCE] file write skipped: " + exception.Message);
            }
        }

        private static string EnvironmentLine()
        {
            return "Unity " + Application.unityVersion + " (" + Application.platform + "), Editor Mono, CPU " +
                   SystemInfo.processorType + " x" + SystemInfo.processorCount +
                   ", run(UTC) " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        // ---------------------------------------------------------------- 发现 / 默认值 / 速率契约

        [Test]
        public void Discovery_Defaults_AndRateContract()
        {
            var node = new ActAnimationNode();
            Assert.That(node.clip, Is.Not.Null, "clip is a non-null AssetPath<AnimationClip> by default.");
            Assert.That(string.IsNullOrEmpty(node.clip.assetPath), Is.True);
            Assert.That(node.loop, Is.False);
            Assert.That(node.speedMultiplier, Is.EqualTo(1f));
            Assert.That(node.length, Is.EqualTo(ActNode.DefaultLength));
            Assert.That(node.start, Is.Zero);

            var descriptor = ActNodeRegistry.Find(typeof(ActAnimationNode));
            Assert.That(descriptor, Is.Not.Null, "ActAnimationNode must be auto-discovered through [ActNode].");
            Assert.That(descriptor.Category, Is.EqualTo("动画"));
            Assert.That(descriptor.DisplayName, Is.EqualTo("动画片段"));
            Assert.That(descriptor.PlayModeOnly, Is.False, "Animation clip node executes in EditMode preview too.");
            Assert.That(descriptor.TypeName, Does.Contain("ActAnimationNode"));
            Assert.That(ActNodeRegistry.Categories, Does.Contain("动画"));
            Assert.That(ActNodeRegistry.Search("动画", "animation").Select(d => d.NodeType), Does.Contain(typeof(ActAnimationNode)));
            Assert.That(ActNodeRegistry.Search("动画", "片段").Select(d => d.NodeType), Does.Contain(typeof(ActAnimationNode)));
            Assert.That(ActNodeRegistry.Search("动画", "不存在的关键词-0719").Select(d => d.NodeType).Contains(typeof(ActAnimationNode)), Is.False);

            // GetPlaybackRate(D) = speedMultiplier * D / length; invalid inputs -> 0.
            node.length = 2f;
            node.speedMultiplier = 1f;
            Assert.That(node.GetPlaybackRate(1f), Is.EqualTo(0.5f));
            node.length = 4f;
            Assert.That(node.GetPlaybackRate(1f), Is.EqualTo(0.25f));
            node.speedMultiplier = 2f;
            Assert.That(node.GetPlaybackRate(1f), Is.EqualTo(0.5f));
            node.length = 0.5f;
            node.speedMultiplier = 1f;
            Assert.That(node.GetPlaybackRate(1f), Is.EqualTo(2f));
            Assert.That(node.GetPlaybackRate(0f), Is.Zero);
            Assert.That(node.GetPlaybackRate(-1f), Is.Zero);
            Assert.That(node.GetPlaybackRate(float.NaN), Is.Zero);
            Assert.That(node.GetPlaybackRate(float.PositiveInfinity), Is.Zero);
            node.speedMultiplier = 0f;
            Assert.That(node.GetPlaybackRate(1f), Is.Zero);
            node.speedMultiplier = float.NaN;
            Assert.That(node.GetPlaybackRate(1f), Is.Zero);

            // Shares the 04 contract formula with ActNodeCompileContext.GetPlaybackRate.
            var problems = new List<ActProblem>();
            var validation = new ActNodeValidationContext(null, 0, 0, node, problems);
            var context = new ActNodeCompileContext(validation, null, null);
            node.speedMultiplier = 1.5f;
            node.length = 2f;
            Assert.That(node.GetPlaybackRate(1f), Is.EqualTo(context.GetPlaybackRate(1f, 1.5f)));
            Assert.That(ActNodeCompileContext.ComputePlaybackRate(1f, 2f, 1.5f), Is.EqualTo(0.75f));
            Assert.That(ActNodeCompileContext.ComputePlaybackRate(0f, 2f, 1f), Is.Zero);
            Assert.That(ActNodeCompileContext.ComputePlaybackRate(1f, 0f, 1f), Is.Zero);
            Assert.That(ActNodeCompileContext.ComputePlaybackRate(1f, 2f, float.NaN), Is.Zero);
        }

        // ---------------------------------------------------------------- 校验

        [Test]
        public void Validation_EmptyClipPath_DisablesThoseNodesWithLocatedErrors_WithoutLoading_AndFixPlays()
        {
            var blank = Animation("blank", string.Empty, 0f, 1f);
            var spaces = Animation("spaces", "   ", 1f, 1f);
            AddTrack(blank);
            AddTrack(spaces);

            foreach (var target in new[] { null, Target })
            {
                var problems = ActValidator.Validate(Asset, target);
                Assert.That(problems.Any(p => p.IsError && p.NodeId == "blank" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                              p.Message.Contains("动画片段资源路径为空")), Is.True, Describe(problems));
                Assert.That(problems.Any(p => p.IsError && p.NodeId == "spaces" && p.TrackIndex == 1 && p.NodeIndex == 0 &&
                                              p.Message.Contains("动画片段资源路径为空")), Is.True, Describe(problems));
            }

            var failed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "两个坏节点都被跳过；空时间线仍按 Duration 播完。");
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty, "An empty path must never reach the loader.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.Zero, "An empty path must never issue a LoadAsync.");
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                p.NodeId == "blank" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                                p.Message.Contains("动画片段资源路径为空")), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                p.NodeId == "spaces" && p.TrackIndex == 1 && p.NodeIndex == 0 &&
                                                p.Message.Contains("动画片段资源路径为空")), Is.True, Describe(Runner.Problems));
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("empty clip path must not touch the Animator");

            // Stop recovers; filling paths makes the same asset playable.
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.Problems, Is.Empty);
            var clipA = CreateTempClipPath("clipA.anim", 1f, 10f);
            var clipB = CreateTempClipPath("clipB.anim", 1f, 10f);
            blank.clip.assetPath = clipA;
            spaces.clip.assetPath = clipB;
            Assert.That(ActValidator.Validate(Asset, Target).Any(p => p.IsError), Is.False, Describe(ActValidator.Validate(Asset, Target)));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2), "Both real temp clip assets are loaded once fixed.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipA, clipB }));
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        [TestCase(-0.0001f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void Validation_InvalidSpeedMultiplier_IsLocatedError(float speed)
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            var node = Animation("speed", clipPath, 0f, 1f, speed: speed);
            AddTrack(node);
            var problems = ActValidator.Validate(Asset, null);
            Assert.That(problems.Any(p => p.IsError && p.NodeId == "speed" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                          p.Message.Contains("speedMultiplier")), Is.True, Describe(problems));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "非法的 speedMultiplier 只禁用该节点。");
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty, "No clip asset is loaded for an invalid node.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.Zero);
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                p.NodeId == "speed" && p.Message.Contains("speedMultiplier")), Is.True,
                Describe(Runner.Problems));
            Runner.Stop();
        }

        [TestCase(0.25f)]
        [TestCase(0.5f)]
        [TestCase(1f)]
        [TestCase(2f)]
        [TestCase(100f)]
        public void Validation_PositiveSpeedMultiplier_IsValid(float speed)
        {
            var node = Animation("speed", "clip.anim", 0f, 1f, speed: speed);
            AddTrack(node);
            var problems = ActValidator.Validate(Asset, Target);
            Assert.That(problems, Is.Empty, Describe(problems));
        }

        [Test]
        public void Validation_MissingAnimator_ReportedOnlyWhenTargetAvailable_AndDisablesOnlyThatNode()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            var node = Animation("anim", clipPath, 0f, 1f);
            AddTrack(node);

            // Structural validation without a target cannot know about the Animator.
            Assert.That(ActValidator.Validate(Asset, null).Any(p => p.IsError), Is.False,
                Describe(ActValidator.Validate(Asset, null)));

            // The window's validation passes target=null, so the editor must not show a bogus missing-Animator error;
            // with a target lacking Animator the error is located and blocking.
            var noAnimator = NewGameObject("Act07_NoAnimator");
            var problems = ActValidator.Validate(Asset, noAnimator);
            Assert.That(problems.Any(p => p.IsError && p.NodeId == "anim" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                          p.Message.Contains("Animator")), Is.True, Describe(problems));

            var runner = NewRunner("Act07_NoAnimatorRunner", out var go);
            runner.SetAssetLoader(Loader);
            var failed = 0;
            var started = 0;
            runner.Failed += _ => failed++;
            runner.Started += _ => started++;
            Assert.That(runner.Play(Asset), Is.True, "缺 Animator 只禁用该节点，不使 Play 失败。");
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(runner.LastError, Is.Null);
            Assert.That(runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty, "Missing Animator is detected at compile time before any load starts.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.Zero);
            Assert.That(runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                p.NodeId == "anim" && p.Message.Contains("Animator")), Is.True,
                Describe(runner.Problems));
            Assert.That(go.GetComponent<Animator>(), Is.Null);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            runner.Stop();

            // Adding an Animator to the target makes the same asset playable.
            noAnimator.AddComponent<Animator>();
            Assert.That(ActValidator.Validate(Asset, noAnimator).Any(p => p.IsError), Is.False,
                Describe(ActValidator.Validate(Asset, noAnimator)));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
        }

        [Test]
        public void Validation_AnimationOverlap_IsErrorOnBothSides_AndBlocksPlay()
        {
            var clipA = CreateTempClipPath("a.anim", 1f, 10f);
            var clipB = CreateTempClipPath("b.anim", 1f, 10f);
            var a = Animation("a", clipA, 0f, 0.5f);
            var b = Animation("b", clipB, 0.4f, 0.5f);
            AddTrack(a);
            AddTrack(b);

            var problems = ActValidator.Validate(Asset, Target);
            var aError = problems.FirstOrDefault(p => p.IsError && p.NodeId == "a" && p.Message.Contains("动画冲突"));
            var bError = problems.FirstOrDefault(p => p.IsError && p.NodeId == "b" && p.Message.Contains("动画冲突"));
            Assert.That(aError, Is.Not.Null, "Overlap must be reported on both sides (A). " + Describe(problems));
            Assert.That(bError, Is.Not.Null, "Overlap must be reported on both sides (B). " + Describe(problems));
            Assert.That(aError.TrackIndex, Is.EqualTo(0));
            Assert.That(aError.NodeIndex, Is.Zero);
            Assert.That(bError.TrackIndex, Is.EqualTo(1));
            Assert.That(bError.NodeIndex, Is.Zero);
            Assert.That(aError.Message, Does.Contain("动画冲突").And.Contain("轨道 2").And.Contain("第 1 个节点")
                .And.Contain("[0, 0.5)").And.Contain("[0.4, 0.9)"), aError.Message);
            Assert.That(bError.Message, Does.Contain("动画冲突").And.Contain("轨道 1").And.Contain("第 1 个节点")
                .And.Contain("[0.4, 0.9)").And.Contain("[0, 0.5)"), bError.Message);

            var failed = 0;
            Runner.Failed += _ => failed++;
            Assert.That(Runner.Play(Asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty, "Overlap is a validation error: no resource load starts.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.Zero);
            Assert.That(Runner.Problems.Count(p => p.IsError && p.Message.Contains("动画冲突")), Is.EqualTo(2), Describe(Runner.Problems));
            Assert.That(Runner.LastError, Does.Contain("动画冲突"), Runner.LastError);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("overlapping animation nodes must not touch the Animator");

            // Endpoint-adjacent intervals are allowed: half-open [start, end).
            b.start = 0.5f;
            b.length = 0.5f;
            var okProblems = ActValidator.Validate(Asset, Target);
            Assert.That(okProblems.Any(p => p.IsError), Is.False, Describe(okProblems));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2), "Both distinct real clip assets are loaded once overlap is fixed.");
        }

        [TestCase(0.2f, 0.3f, true)] // B inside A
        [TestCase(0f, 1f, true)] // identical
        [TestCase(0f, 0.5f, true)] // same start, shorter
        [TestCase(0.5f, 1f, true)] // partial overlap across A's end
        [TestCase(1f, 0.5f, false)] // endpoint-adjacent after A
        [TestCase(1.5f, 0.2f, false)] // gap after A
        public void Validation_AnimationOverlapShapes(float bStart, float bLength, bool expectConflict)
        {
            AddTrack(Animation("a", "a.anim", 0f, 1f));
            AddTrack(Animation("b", "b.anim", bStart, bLength));
            var problems = ActValidator.Validate(Asset, Target);
            var conflictCount = problems.Count(p => p.IsError && p.Message.Contains("动画冲突"));
            Assert.That(conflictCount, Is.EqualTo(expectConflict ? 2 : 0), Describe(problems));
        }

        [Test]
        public void Validation_InvalidTimeAnimationNode_IsNotAnOverlapClaim()
        {
            AddTrack(Animation("a", "a.anim", 0f, 1f));
            AddTrack(Animation("bad", "b.anim", 0.2f, 0.001f));
            var problems = ActValidator.Validate(Asset, Target);
            Assert.That(problems.Any(p => p.IsError && p.NodeId == "bad" && p.Message.Contains("开始时间或时长无效")), Is.True,
                Describe(problems));
            Assert.That(problems.Any(p => p.Message.Contains("动画冲突")), Is.False, Describe(problems));
        }

        [Test]
        public void Validation_NonAnimationNodes_DoNotClaimTheAnimationChannel()
        {
            AddTrack(Animation("a", "a.anim", 0f, 1f));
            AddTrack(new ActEventKeyNode { id = "evt", key = "k", start = 0f, length = 1f });
            AddTrack(new ActTransformNode { id = "tr", start = 0f, length = 1f });
            AddTrack(Animation("b", "b.anim", 2f, 0.5f));
            var problems = ActValidator.Validate(Asset, Target);
            Assert.That(problems.Any(p => p.IsError), Is.False, Describe(problems));
        }

        [Test]
        public void Validation_SameTrackOverlapAndAnimationConflict_BothReported()
        {
            AddTrack(Animation("a", "a.anim", 0f, 1f), Animation("b", "b.anim", 0.5f, 1f));
            var problems = ActValidator.Validate(Asset, Target);
            Assert.That(problems.Any(p => p.IsError && p.Message.Contains("与同轨道第")), Is.True, Describe(problems));
            Assert.That(problems.Any(p => p.IsError && p.Message.Contains("动画冲突")), Is.True, Describe(problems));
        }

        [Test]
        public void Serialization_RoundTripsClipPathLoopSpeedAndTime()
        {
            var node = Animation("ser", "Assets/Res/Act07/roundtrip.anim", 0.5f, 2.5f, loop: true, speed: 1.75f);
            AddTrack(node);
            var path = TempFolder + "/RoundTrip.asset";
            AssetDatabase.CreateAsset(Asset, path);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var reloaded = AssetDatabase.LoadAssetAtPath<ActAsset>(path);
            Assert.That(reloaded, Is.Not.Null);
            try
            {
                Assert.That(reloaded.tracks.Count, Is.EqualTo(1));
                Assert.That(reloaded.tracks[0].nodes.Count, Is.EqualTo(1));
                var loadedNode = reloaded.tracks[0].nodes[0] as ActAnimationNode;
                Assert.That(loadedNode, Is.Not.Null, "SerializeReference must round-trip the ActAnimationNode subtype.");
                Assert.That(loadedNode.clip, Is.Not.Null);
                Assert.That(loadedNode.clip.assetPath, Is.EqualTo("Assets/Res/Act07/roundtrip.anim"));
                Assert.That(loadedNode.loop, Is.True);
                Assert.That(loadedNode.speedMultiplier, Is.EqualTo(1.75f));
                Assert.That(loadedNode.start, Is.EqualTo(0.5f));
                Assert.That(loadedNode.length, Is.EqualTo(2.5f));
                Assert.That(loadedNode.id, Is.EqualTo("ser"));

                using (var serialized = new SerializedObject(reloaded))
                {
                    serialized.Update();
                    var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                    Assert.That(nodeProperty, Is.Not.Null);
                    var clipProperty = nodeProperty.FindPropertyRelative("clip");
                    Assert.That(clipProperty, Is.Not.Null, "clip must be a serialized field of ActAnimationNode.");
                    var pathProperty = clipProperty.FindPropertyRelative("assetPath");
                    Assert.That(pathProperty, Is.Not.Null);
                    Assert.That(pathProperty.propertyType, Is.EqualTo(SerializedPropertyType.String));
                    Assert.That(pathProperty.stringValue, Is.EqualTo("Assets/Res/Act07/roundtrip.anim"));
                    Assert.That(nodeProperty.FindPropertyRelative("loop").boolValue, Is.True);
                    Assert.That(nodeProperty.FindPropertyRelative("speedMultiplier").floatValue, Is.EqualTo(1.75f));
                    var names = ActNodeProperties.Fields(nodeProperty).Select(p => p.name).ToList();
                    Assert.That(names, Is.EquivalentTo(new[] { "clip", "loop", "speedMultiplier" }),
                        "Auto-field enumeration lists the three public animation fields, not id/start/length.");
                }
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
            }
        }

        // ---------------------------------------------------------------- 进入 / 采样 / 末帧 / 退出恢复

        [Test]
        public void Enter_TakesOverAnimator_SamplesSourceTime_NonLoopStopsAtLastFrame_RestoresAndReplays()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            var node = Animation("anim", clipPath, 0f, 2f);
            AddTrack(node);

            Assert.That(ActValidator.Validate(Asset, Target).Any(p => p.IsError), Is.False, Describe(ActValidator.Validate(Asset, Target)));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "EditorFallbackLoader settles synchronously inside Play.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1), "Prepare issues one clip load through the borrowed IAssetLoader.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }), "The accepted real asset path is held by the loader.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero, "Nothing is released while the session is alive.");
            AssertAnimatorOriginal("the Animator is not touched until the node enters its interval");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);

            // Tick(0) enters at local 0 -> source 0 -> x = 0; the Animator is taken over by the manual PlayableGraph.
            Runner.Tick(0f);
            Assert.That(Runner.CurrentTime, Is.Zero);
            AssertAnimatorTakenOver("after entering at t=0");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1), "One Manual PlayableGraph per enter.");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.EqualTo(2),
                "The first evaluation enters (OnEnter samples once) and settles the active node at local 0 (OnTick samples once).");
            AssertX(0f, "t=0 -> source 0");

            // source(t) = t * D / L = t * 1 / 2; x = 10 * source.
            Runner.Tick(0.5f); // t = 0.5 -> source 0.25 -> x 2.5
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f).Within(1e-6f));
            AssertX(2.5f, "t=0.5, L=2, D=1 -> source 0.25");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1), "Steady ticks never create another graph.");

            Runner.Tick(0.5f); // t = 1.0 -> source 0.5 -> x 5
            AssertX(5f, "t=1.0 -> source 0.5");
            Runner.Tick(0.5f); // t = 1.5 -> source 0.75 -> x 7.5
            AssertX(7.5f, "t=1.5 -> source 0.75");
            Runner.Tick(0.25f); // t = 1.75 -> source 0.875 -> x 8.75
            AssertX(8.75f, "t=1.75 -> source 0.875");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.EqualTo(6), "2 (enter + t=0 settle) + 4 steady ticks.");

            // t = 2.0: the kernel settles u=1 (last frame) then exits -> natural completion, Animator restored, graph destroyed.
            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "Natural completion at Duration.");
            Assert.That(Runner.CurrentTime, Is.EqualTo(2f).Within(1e-6f));
            AssertAnimatorOriginal("after natural completion the original controller/enabled/rootMotion/culling are restored");
            // Restoring runtimeAnimatorController re-binds the Animator: Unity resets the animated property to the original
            // controller's state (here 0). The node's "last frame" guarantee applies while it is active; holding at D is
            // verified in NonLoop_SpeedMultiplierCompletesClipEarly_ThenHoldsLastFrame_EvenIfClipWrapModeLoops.
            Assert.That(Target.transform.localPosition.x, Is.EqualTo(0f).Within(1e-3f),
                "After exit the original controller is in charge again (Unity re-binds and resets the animated property).");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero, "PlayableGraph is destroyed on exit.");
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.EqualTo(7), "The end boundary is settled with u=1 before exit.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1), "The accepted clip is released exactly once at natural completion.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty, "No loaded address remains after natural completion.");

            // Node data was never written by the runtime.
            Assert.That(node.start, Is.Zero);
            Assert.That(node.length, Is.EqualTo(2f));
            Assert.That(node.loop, Is.False);
            Assert.That(node.speedMultiplier, Is.EqualTo(1f));
            Assert.That(node.clip.assetPath, Is.EqualTo(clipPath));

            // Replay loads again, takes over again, samples from 0 and restores again.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2), "Each session asks the loader again (no stale clip cached in the node).");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));
            AssertAnimatorOriginal("before the replay's first Tick");
            Runner.Tick(0.25f); // t = 0.25 -> source 0.125 -> x 1.25
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertAnimatorTakenOver("replay takeover");
            AssertX(1.25f, "replay t=0.25 -> source 0.125");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(1));
            Runner.Tick(1.5f); // t = 1.75 -> local 1.75 -> source 0.875 -> x 8.75 (still active)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(8.75f, "replay t=1.75 -> source 0.875 -> x 8.75");
            Runner.Tick(0.25f); // t = 2.0 -> end -> natural completion, restore, destroy
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after replay completion");
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.EqualTo(11),
                "7 evaluations in the first session (enter + t=0 settle + 4 steady ticks + end settle) + 4 in replay (enter + t=0.25 settle + t=1.75 + end settle).");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2), "One release per session.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
        }

        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public void AnimatorOriginalStateVariants_AreRestoredExactly_OnStop(bool originalEnabled, bool originalRootMotion)
        {
            Animator.enabled = originalEnabled;
            Animator.applyRootMotion = originalRootMotion;
            Animator.cullingMode = AnimatorCullingMode.CullCompletely;
            AddTrack(Animation("anim", CreateTempClipPath("clip.anim", 1f, 10f), 0f, 2f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.5f);
            AssertAnimatorTakenOver("while active");
            AssertX(2.5f, "t=0.5");

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Animator.runtimeAnimatorController, Is.SameAs(OriginalController));
            Assert.That(Animator.enabled, Is.EqualTo(originalEnabled));
            Assert.That(Animator.applyRootMotion, Is.EqualTo(originalRootMotion));
            Assert.That(Animator.cullingMode, Is.EqualTo(AnimatorCullingMode.CullCompletely));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
        }

        [Test]
        public void NonLoop_SpeedMultiplierCompletesClipEarly_ThenHoldsLastFrame_EvenIfClipWrapModeLoops()
        {
            // Clip wrapMode=Loop is ignored: the node's loop flag governs; non-loop clamps source to [0, D].
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f, wrapMode: WrapMode.Loop);
            Assert.That(LoadTempClip(clipPath).wrapMode, Is.EqualTo(WrapMode.Loop),
                "The persisted temp clip must keep its Loop wrap mode for this scenario.");
            AddTrack(Animation("anim", clipPath, 0f, 2f, loop: false, speed: 2f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Runner.Tick(0.25f); // t=0.25 -> rate = 2*1/2 = 1 -> source 0.25 -> x 2.5
            AssertX(2.5f, "mult=2, t=0.25");
            Runner.Tick(0.25f); // t=0.5 -> source 0.5 -> x 5
            AssertX(5f, "mult=2, t=0.5");
            Runner.Tick(0.25f); // t=0.75 -> source 0.75 -> x 7.5
            AssertX(7.5f, "mult=2, t=0.75");
            Runner.Tick(0.25f); // t=1.0 -> source 1.0 -> x 10 (clip end reached at half the node length)
            AssertX(10f, "mult=2, t=1.0 -> clip end");
            Runner.Tick(0.5f); // t=1.5 -> source stays clamped at D=1 -> x 10 (not wrapped despite clip.wrapMode=Loop)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(10f, "mult=2, t=1.5 -> holds last frame");
            AssertAnimatorTakenOver("still active until node end");
            Runner.Tick(0.5f); // t=2.0 -> node end
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after node end");
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
        }

        [Test]
        public void Loop_WrapsModuloNaturalDuration_AtEndAndMidNode()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);

            // (a) loop with multiplier 1: one full pass over the node; source wraps to 0 at the final boundary.
            AddTrack(Animation("loop1", clipPath, 0f, 2f, loop: true, speed: 1f));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Runner.Tick(0.5f); // t=0.5 -> src 0.25 -> 2.5
            AssertX(2.5f, "loop L=2 t=0.5");
            Runner.Tick(0.5f); // t=1.0 -> src 0.5 -> 5
            AssertX(5f, "loop L=2 t=1.0");
            Runner.Tick(0.5f); // t=1.5 -> src 0.75 -> 7.5
            AssertX(7.5f, "loop L=2 t=1.5");
            Runner.Tick(0.25f); // t=1.75 -> src 0.875 -> 8.75 (approaching D while still active)
            AssertX(8.75f, "loop L=2 t=1.75");
            Runner.Tick(0.25f); // t=2.0 (node end) -> src (2.0*0.5)=1.0 mod 1 = 0 -> x 0 at the end boundary
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after loop node end");
            // The end-boundary sample is settled and then the node exits; restoring the original controller re-binds
            // the Animator and resets the animated property, so the post-exit value is not evidence of the wrap.
            // The mid-node wrap in (b) below is observed while the node is still Playing and is the discriminating check.
            Assert.That(Target.transform.localPosition.x, Is.EqualTo(0f).Within(1e-3f),
                "After node end the restored original controller owns the property again.");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);

            // (b) loop with multiplier 2: rate = 2*1/2 = 1 -> source wraps mid-node at t=1.0 (and again at t=2.0).
            Asset.tracks.Clear();
            AddTrack(Animation("loop2", clipPath, 0f, 2f, loop: true, speed: 2f));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Runner.Tick(0.25f); // t=0.25 -> src 0.25 -> 2.5
            AssertX(2.5f, "loop mult=2 t=0.25");
            Runner.Tick(0.5f); // t=0.75 -> src 0.75 -> 7.5
            AssertX(7.5f, "loop mult=2 t=0.75");
            Runner.Tick(0.25f); // t=1.0 -> src 1.0 mod 1 = 0 -> 0 (wrap inside the node)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(0f, "loop mult=2 t=1.0 -> source wraps to 0 mid-node");
            AssertAnimatorTakenOver("still active after mid-node wrap");
            Runner.Tick(0.25f); // t=1.25 -> src 0.25 -> 2.5
            AssertX(2.5f, "loop mult=2 t=1.25");
            Runner.Tick(0.5f); // t=1.75 -> src 0.75 -> 7.5
            AssertX(7.5f, "loop mult=2 t=1.75");
            Runner.Tick(0.25f); // t=2.0 -> src 2.0 mod 1 = 0 -> 0, node ends
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after mult=2 loop node end");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2), "Each Play session loads the clip once.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2), "Each session releases its accepted clip once.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
        }

        // ---------------------------------------------------------------- 时长拉伸

        [Test]
        public void TimeStretch_SameLocalTime_SourceProgressInverselyProportionalToLength_WithEvidence()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            var clip = LoadTempClip(clipPath);
            var node = Animation("stretch", clipPath, 0f, 2f);
            AddTrack(node);

            // Hand-calculated expectations (D = clip.length = 1, speedMultiplier = 1):
            //   source = t * D / L;  x = 10 * source.
            // Values are read only while the node is active (t < L): at t = L the kernel settles u=1 and then exits,
            // restoring the original Animator controller (Unity re-binds and resets animated properties), so t = L is
            // not observable on the target afterwards. Last-frame clamping at D while active is covered by the
            // NonLoop_SpeedMultiplierCompletesClipEarly_ThenHoldsLastFrame_EvenIfClipWrapModeLoops test.
            var lengths = new[] { 2f, 4f };
            var timesFor2 = new[] { 0.25f, 0.5f, 1f, 1.5f };
            var timesFor4 = new[] { 0.25f, 0.5f, 1f, 1.5f, 2f, 3f };
            var expected = new Dictionary<string, float>
            {
                { "2|0.25", 1.25f }, { "2|0.5", 2.5f }, { "2|1", 5f }, { "2|1.5", 7.5f },
                { "4|0.25", 0.625f }, { "4|0.5", 1.25f }, { "4|1", 2.5f }, { "4|1.5", 3.75f }, { "4|2", 5f }, { "4|3", 7.5f }
            };
            var observed = new Dictionary<string, float>();
            var rows = new StringBuilder();
            rows.AppendLine("length\tlocalTime\tnormalizedProgress\tclipNaturalDuration\trate\tsourceTime(from sampled x)\tsampled localPosition.x\texpected x\texpected sourceTime");
            foreach (var length in lengths)
            {
                node.length = length;
                var times = length < 3f ? timesFor2 : timesFor4;
                foreach (var t in times)
                {
                    Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                    Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
                    AssertAnimatorOriginal("before Tick t=" + F(t) + " L=" + F(length));
                    Runner.Tick(t);
                    var x = Target.transform.localPosition.x;
                    observed[F(length) + "|" + F(t)] = x;
                    var rate = 1f * 1f / length;
                    var source = t * rate;
                    var key = F(length) + "|" + F(t);
                    Assert.That(x, Is.EqualTo(expected[key]).Within(1e-3f),
                        "Sampled x at L=" + F(length) + ", t=" + F(t) + " (expected x=" + F(expected[key]) +
                        " from source=" + F(source) + "); observed=" + F(x));
                    rows.AppendLine(F(length) + "\t" + F(t) + "\t" + F(t / length) + "\t" + F(clip.length) + "\t" + F(rate) +
                                    "\t" + F(x / 10f) + "\t" + F(x) + "\t" + F(expected[key]) + "\t" + F(source));
                    Runner.Stop();
                    AssertAnimatorOriginal("after Stop");
                }
            }

            // Same local time t on the shared timeline (both values observed while active): L=4 progress is exactly
            // half of L=2 progress, i.e. the doubled node is visually slower.
            foreach (var t in new[] { 0.25f, 0.5f, 1f, 1.5f })
            {
                var x2 = observed["2|" + F(t)];
                var x4 = observed["4|" + F(t)];
                Assert.That(x4, Is.EqualTo(x2 * 0.5f).Within(1e-3f),
                    "At the same local time t=" + F(t) + " the doubled length samples half the source time: L=2 x=" + F(x2) + ", L=4 x=" + F(x4));
            }

            // Same normalized progress u = t / L: both lengths sample the same clip position while active.
            Assert.That(observed["2|0.5"], Is.EqualTo(2.5f).Within(1e-3f), "u=0.25 with L=2 -> source 0.25D.");
            Assert.That(observed["4|1"], Is.EqualTo(2.5f).Within(1e-3f), "u=0.25 with L=4 -> source 0.25D (u*D, independent of L).");
            Assert.That(observed["2|1"], Is.EqualTo(5f).Within(1e-3f), "u=0.5 with L=2 -> source 0.5D.");
            Assert.That(observed["4|2"], Is.EqualTo(5f).Within(1e-3f), "u=0.5 with L=4 -> source 0.5D.");
            Assert.That(observed["2|1.5"], Is.EqualTo(7.5f).Within(1e-3f), "u=0.75 with L=2 -> source 0.75D.");
            Assert.That(observed["4|3"], Is.EqualTo(7.5f).Within(1e-3f), "u=0.75 with L=4 -> source 0.75D.");

            // Compressed lengths also follow the formula at the same local time t=0.125 (active for all: 0.125 < L):
            //   L=1 -> source 0.125 -> x 1.25;  L=0.5 -> source 0.25 -> x 2.5;  L=0.25 -> source 0.5 -> x 5.
            foreach (var length in new[] { 1f, 0.5f, 0.25f })
            {
                node.length = length;
                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Runner.Tick(0.125f);
                var x = Target.transform.localPosition.x;
                var expectedX = 10f * 0.125f / length;
                Assert.That(x, Is.EqualTo(expectedX).Within(1e-3f),
                    "Compressed L=" + F(length) + " at t=0.125: source = 0.125/L, x=" + F(x));
                rows.AppendLine(F(length) + "\t" + F(0.125f) + "\t" + F(0.125f / length) + "\t" + F(clip.length) + "\t" + F(1f / length) +
                                "\t" + F(x / 10f) + "\t" + F(x) + "\t" + F(expectedX) + "\t" + F(0.125f / length));
                Runner.Stop();
                AssertAnimatorOriginal("after compressed Stop");
            }

            var report = new StringBuilder();
            report.AppendLine("Act 07 animation time-stretch measurements (real ActAnimationNode + Animator + Manual PlayableGraph, EditMode)");
            report.AppendLine("Environment: " + EnvironmentLine());
            report.AppendLine("Clip: linear localPosition.x 0 -> 10 over [0, 1]s (D = clip.length = 1s); loop=false; Runner.Speed=1; speedMultiplier=1; node start=0");
            report.AppendLine("Formula: rate = speedMultiplier * D / L; sourceTime(t) = t * rate = t * speedMultiplier * D / L; x = 10 * sourceTime");
            report.AppendLine("Reading: sampled localPosition.x divided by 10 = observed source time. Each row = fresh Play/Tick(t)/Stop with a real Animator takeover; rows are read while the node is active (t < L).");
            report.AppendLine("Note: " + ArchitectureNote);
            report.AppendLine("Same local time t (same timeline position): L=4 source = 0.5 * L=2 source (observed x ratio 0.5) at t = 0.25, 0.5, 1.0, 1.5.");
            report.AppendLine("Same normalized progress u=t/L (u = 0.25, 0.5, 0.75): source = u*D independent of L (both lengths sample the same clip position).");
            report.AppendLine("Boundary note: at t = L the kernel settles u=1 and immediately exits; restoring the original Animator controller re-binds it (Unity resets the animated property), so the target is read only while active. Non-loop clamping at D while active is verified by NonLoop_SpeedMultiplierCompletesClipEarly_ThenHoldsLastFrame_EvenIfClipWrapModeLoops.");
            report.AppendLine();
            report.Append(rows);
            WriteEvidence("07-stretch-data.txt", report.ToString());
        }

        [Test]
        public void LiveLengthEdit_NextEvaluationUsesNewRate_WithoutRebuild_AndRebuiltSessionMatches()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            var node = Animation("live", clipPath, 0f, 2f);
            AddTrack(node);

            var rows = new StringBuilder();
            rows.AppendLine("step\tlength\ttime/local\tobserved x\texpected x\tactiveGraphs\tnote");
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Runner.Tick(0.5f); // compiled L=2: t=0.5 -> source 0.25 -> x 2.5
            AssertX(2.5f, "initial L=2, t=0.5");
            rows.AppendLine("compiled L=2\tt=0.5\t0.5\t" + F(Target.transform.localPosition.x) + "\t2.5\t" + ActAnimationNode.DiagnosticActiveGraphs + "\tinitial");

            // Change the shared node data mid-session; no recompilation. The next evaluation must read the current length.
            node.length = 4f;
            Assert.That(Runner.Duration, Is.EqualTo(2f).Within(1e-6f), "Compiled boundaries/duration stay the compile-time snapshot until rebuild.");
            Assert.That(Runner.Seek(0.5f), Is.True);
            AssertX(1.25f, "live L=4 (no rebuild), Seek t=0.5 -> source 0.125 -> x 1.25 (was 2.5 at L=2)");
            rows.AppendLine("live length=4 (same session)\tSeek(0.5)\t0.5\t" + F(Target.transform.localPosition.x) + "\t1.25\t" + ActAnimationNode.DiagnosticActiveGraphs + "\tnew rate immediately, no compile-time cache");
            Assert.That(Runner.Seek(1f), Is.True);
            AssertX(2.5f, "live L=4, Seek t=1.0 -> source 0.25 -> x 2.5");
            rows.AppendLine("live length=4 (same session)\tSeek(1.0)\t1.0\t" + F(Target.transform.localPosition.x) + "\t2.5\t" + ActAnimationNode.DiagnosticActiveGraphs + "\t");
            Assert.That(Runner.Seek(1.5f), Is.True);
            AssertX(3.75f, "live L=4, Seek t=1.5 -> source 0.375 -> x 3.75 (old L=2 would be source 0.75 -> x 7.5)");
            AssertAnimatorTakenOver("live L=4 Seek(1.5) keeps the node's Animator takeover");
            rows.AppendLine("live length=4 (same session)\tSeek(1.5)\t1.5\t" + F(Target.transform.localPosition.x) + "\t3.75\t" + ActAnimationNode.DiagnosticActiveGraphs + "\told boundary at 2.0 still active in the compiled snapshot; live rate 0.25");

            node.length = 0.5f;
            Assert.That(Runner.Seek(0.25f), Is.True);
            AssertX(5f, "live L=0.5 (no rebuild), Seek t=0.25 -> rate 2 -> source 0.5 -> x 5");
            rows.AppendLine("live length=0.5 (same session)\tSeek(0.25)\t0.25\t" + F(Target.transform.localPosition.x) + "\t5\t" + ActAnimationNode.DiagnosticActiveGraphs + "\tcompressed: 4x rate vs L=2");
            Assert.That(Runner.Duration, Is.EqualTo(2f).Within(1e-6f), "Boundaries are still the old compile-time snapshot.");

            // Stop the old session; rebuild with length=4. Evaluations must match the live-rate values above.
            Runner.Stop();
            Assert.That(node.length, Is.EqualTo(0.5f), "The runtime never rewrites node.length.");
            AssertAnimatorOriginal("after Stop of the live-edited session");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            node.length = 4f;
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.Duration, Is.EqualTo(4f).Within(1e-6f), "Rebuilt session picks up the new length for boundaries/duration.");
            Runner.Tick(0.5f);
            AssertX(1.25f, "rebuilt L=4, t=0.5 -> x 1.25 (matches live edit)");
            rows.AppendLine("rebuilt session L=4\tTick(0.5)\t0.5\t" + F(Target.transform.localPosition.x) + "\t1.25\t" + ActAnimationNode.DiagnosticActiveGraphs + "\tmatches live edit");
            Runner.Tick(0.5f); // t=1.0
            AssertX(2.5f, "rebuilt L=4, t=1.0 -> x 2.5");
            rows.AppendLine("rebuilt session L=4\tTick(1.0)\t1.0\t" + F(Target.transform.localPosition.x) + "\t2.5\t" + ActAnimationNode.DiagnosticActiveGraphs + "\t");
            Runner.Tick(0.5f); // t=1.5
            AssertX(3.75f, "rebuilt L=4, t=1.5 -> x 3.75 (matches live edit)");
            rows.AppendLine("rebuilt session L=4\tTick(1.5)\t1.5\t" + F(Target.transform.localPosition.x) + "\t3.75\t" + ActAnimationNode.DiagnosticActiveGraphs + "\tmatches live edit");
            Runner.Tick(1f); // t=2.5 -> beyond the old 2.0 boundary, still inside the rebuilt [0,4) interval
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "Rebuilt session stays active past the old 2.0s boundary.");
            AssertX(6.25f, "rebuilt L=4, t=2.5 -> source 0.625 -> x 6.25");
            rows.AppendLine("rebuilt session L=4\tTick(2.5)\t2.5\t" + F(Target.transform.localPosition.x) + "\t6.25\t" + ActAnimationNode.DiagnosticActiveGraphs + "\tcontinues past old 2.0s boundary");
            Runner.Tick(1.5f); // t=4.0 -> end
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after rebuilt natural completion");
            Assert.That(node.length, Is.EqualTo(4f), "Node data unchanged by playback.");
            rows.AppendLine("rebuilt session L=4\tTick(4.0)\t4.0\t(restored)\t-\t0\tnatural end; Animator restored");

            var report = new StringBuilder();
            report.AppendLine("Act 07 live/rebuild length edit measurements (real ActAnimationNode + Animator + Manual PlayableGraph, EditMode)");
            report.AppendLine("Environment: " + EnvironmentLine());
            report.AppendLine("Clip: linear localPosition.x 0 -> 10 over [0, 1]s (D=1); loop=false; Runner.Speed=1; speedMultiplier=1; node start=0 initially length=2");
            report.AppendLine("What is measured: changing node.length between Seek/Tick calls inside the same compiled session (no rebuild); then Stop + Play rebuild with length=4.");
            report.AppendLine("Formula: rate = speedMultiplier * D / L evaluated from the live node length at every evaluation; session boundaries remain the compile-time snapshot.");
            report.AppendLine();
            report.Append(rows);
            WriteEvidence("07-stretch-live-length.txt", report.ToString());
        }

        [Test]
        public void SpeedMultiplier_ScalesSourceRate_AndRunnerSpeed_OnlyScalesTimeAdvance()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            var node = Animation("speed", clipPath, 0f, 2f);
            AddTrack(node);

            // speedMultiplier scales the local mapping: L=2, D=1 -> base rate 0.5; mult=2 -> rate 1; mult=0.5 -> rate 0.25.
            var cases = new[]
            {
                new { Mult = 1f, ExpectedX = 1.25f },
                new { Mult = 2f, ExpectedX = 2.5f },
                new { Mult = 0.5f, ExpectedX = 0.625f }
            };
            foreach (var c in cases)
            {
                node.speedMultiplier = c.Mult;
                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Runner.Tick(0.25f); // t=0.25
                AssertX(c.ExpectedX, "speedMultiplier=" + F(c.Mult) + " at t=0.25 (source = 0.25*mult*1/2)");
                Runner.Stop();
                AssertAnimatorOriginal("after Stop");
            }

            // Runner.Speed only scales how fast the timeline advances: at the same CurrentTime the sampled source is identical.
            node.speedMultiplier = 1f;
            var xAtTime = new Dictionary<float, float>();
            foreach (var speed in new[] { 1f, 2f, 0.5f })
            {
                Runner.Speed = speed;
                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Runner.Tick(0.5f / speed); // dt * Speed = 0.5 -> CurrentTime 0.5
                Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f).Within(1e-5f), "Runner.Speed=" + F(speed));
                xAtTime[speed] = Target.transform.localPosition.x;
                AssertX(2.5f, "Speed=" + F(speed) + " reaches CurrentTime=0.5 -> source 0.25 -> x 2.5");
                Runner.Stop();
            }

            Assert.That(xAtTime[1f], Is.EqualTo(xAtTime[2f]).Within(1e-5f));
            Assert.That(xAtTime[1f], Is.EqualTo(xAtTime[0.5f]).Within(1e-5f));

            // Speed=2 completes the same timeline in half the wall-clock ticks; local mapping & node length unchanged.
            Runner.Speed = 2f;
            node.length = 2f;
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Runner.Tick(0.5f); // wall 0.5 * 2 -> t=1.0 -> source 0.5 -> x 5
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f).Within(1e-5f));
            AssertX(5f, "Speed=2, wall 0.5s -> t=1.0 -> x 5");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f); // wall 0.25 * 2 -> t=1.5 -> source 0.75 -> x 7.5; local mapping unchanged by Speed
            Assert.That(Runner.CurrentTime, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(7.5f, "Speed=2, wall 0.75s -> t=1.5 -> source 0.75 -> x 7.5 (same mapping as Speed=1 at t=1.5)");
            AssertAnimatorTakenOver("Speed=2 still active at t=1.5");
            Runner.Tick(0.25f); // wall 0.25 -> t=2.0 -> end (half the wall-clock time of Speed=1)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(2f).Within(1e-5f));
            AssertAnimatorOriginal("Speed=2 completion restores the Animator");
            Runner.Speed = 1f;
        }

        // ---------------------------------------------------------------- Seek / Pause / 顺序 / 多 Runner / Act Loop

        [Test]
        public void Seek_ArbitraryTimes_MatchesForwardPlayback_AndRestoresAnimatorAfterLeaving()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            AddTrack(Animation("seek", clipPath, 0.5f, 1f)); // [0.5, 1.5), rate = 1
            Target.transform.localPosition = new Vector3(7.25f, 0f, 0f); // sentinel for "never sampled"

            var times = new[] { 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.4f, 1.5f };
            // Forward reference: fresh Play + one Tick(t) per time (big-step forward playback; times are within [0, Duration]).
            var forwardX = new Dictionary<float, float>();
            var forwardTakenOver = new Dictionary<float, bool>();
            foreach (var t in times)
            {
                Target.transform.localPosition = new Vector3(7.25f, 0f, 0f);
                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Runner.Tick(t);
                forwardX[t] = Target.transform.localPosition.x;
                forwardTakenOver[t] = Animator.runtimeAnimatorController == null;
                Runner.Stop();
                AssertAnimatorOriginal("after forward Stop");
            }

            // Seek: one session, Seek to every time; values and takeover state must equal forward playback.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            foreach (var t in times)
            {
                Assert.That(Runner.Seek(t), Is.True, "Seek(" + F(t) + ")");
                Assert.That(Runner.CurrentTime, Is.EqualTo(t).Within(1e-5f));
                var inInterval = t >= 0.5f && t < 1.5f;
                // While active the sampled x is 10 * (t - 0.5). Before the start the target is untouched (sentinel 7.25);
                // at/after the end the node has exited and restoring the original controller re-binds the Animator,
                // returning the animated property to the original controller's state (7.25 here).
                var expectedX = inInterval ? (t - 0.5f) * 10f : 7.25f;
                Assert.That(Target.transform.localPosition.x, Is.EqualTo(expectedX).Within(1e-3f),
                    "Seek(" + F(t) + ") sampled x must equal forward playback (" + F(forwardX[t]) + ").");
                Assert.That(Target.transform.localPosition.x, Is.EqualTo(forwardX[t]).Within(1e-3f),
                    "Seek(" + F(t) + ") vs forward x mismatch.");
                var takenOver = Animator.runtimeAnimatorController == null;
                Assert.That(takenOver, Is.EqualTo(forwardTakenOver[t]), "Seek(" + F(t) + ") takeover state.");
                Assert.That(Animator.runtimeAnimatorController == null, Is.EqualTo(inInterval),
                    "Animator is controlled exactly while the node interval contains t=" + F(t));
                Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(inInterval ? 1 : 0),
                    "Graph active exactly while t is inside the node interval (" + F(t) + ").");
                if (inInterval)
                {
                    AssertAnimatorTakenOver("inside interval at t=" + F(t));
                }
                else
                {
                    AssertAnimatorOriginal("outside interval at t=" + F(t));
                }
            }

            // Leaving an active interval through Seek restores the Animator; seeking back in re-takes it.
            Assert.That(Runner.Seek(0.75f), Is.True);
            AssertX(2.5f, "Seek back into interval t=0.75 -> source 0.25 -> x 2.5");
            AssertAnimatorTakenOver("Seek(0.75) re-takes over the Animator");
            Assert.That(Runner.Seek(0.25f), Is.True);
            AssertAnimatorOriginal("Seek before start restores the Animator");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            AssertX(7.25f, "Leaving the interval via Seek restores the original controller, which re-binds and resets the animated property (7.25).");
            Assert.That(Runner.Seek(1.25f), Is.True);
            AssertX(7.5f, "Seek(1.25) -> local 0.75 -> source 0.75 -> x 7.5");
            AssertAnimatorTakenOver("Seek(1.25)");
            Assert.That(Runner.Seek(1.5f), Is.True);
            AssertAnimatorOriginal("Seek to the end boundary exits and restores the Animator");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            AssertX(7.25f, "Seek(1.5) settles the end boundary, exits and restores the original controller (7.25).");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(ActAnimationNode.DiagnosticGraphsDestroyed),
                "Every created graph is destroyed after Seek leaves all intervals.");

            // Paused + Seek uses the same mapping and keeps the Paused state.
            Assert.That(Runner.Seek(0.75f), Is.True);
            Runner.Pause();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Paused));
            Assert.That(Runner.Seek(1.25f), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Paused));
            AssertX(7.5f, "Paused Seek(1.25) -> x 7.5");
            AssertAnimatorTakenOver("Paused Seek inside interval");
            Assert.That(Runner.Seek(0.25f), Is.True);
            AssertAnimatorOriginal("Paused Seek before the interval restores the Animator");
            Assert.That(Runner.Seek(0.75f), Is.True);
            Runner.Resume();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f); // t=1.0 -> local 0.5 -> x 5
            AssertX(5f, "Resume after paused Seek(0.75) -> t=1.0 -> x 5");
            Runner.Stop();
            AssertAnimatorOriginal("after final Stop");
        }

        [Test]
        public void Pause_DoesNotSample_AndResumeContinuesMapping()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            AddTrack(Animation("pause", clipPath, 0f, 2f));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Runner.Tick(0.5f);
            AssertX(2.5f, "t=0.5");
            var evaluates = ActAnimationNode.DiagnosticEvaluates;
            Runner.Pause();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Paused));
            Runner.Tick(0.5f);
            Runner.Tick(0.5f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.EqualTo(evaluates), "Paused ticks never call Evaluate.");
            AssertX(2.5f, "paused: sampled value unchanged");
            AssertAnimatorTakenOver("paused inside interval keeps the Animator controlled");
            Runner.Resume();
            Runner.Tick(0.5f); // t=1.0 -> x 5
            AssertX(5f, "resumed t=1.0 -> x 5");
            Runner.Stop();
            AssertAnimatorOriginal("after Stop");
        }

        [Test]
        public void SequentialAnimationNodes_OnSameTarget_HandOffCleanly_AndReleaseEachAcceptedClipOnce()
        {
            var clipA = CreateTempClipPath("a.anim", 1f, 10f, clipName: "clipA");
            var clipB = CreateTempClipPath("b.anim", 1f, 20f, clipName: "clipB");
            // A and B are endpoint-adjacent on the same target (allowed): A [0,1), B [1,2).
            AddTrack(Animation("a", clipA, 0f, 1f));
            AddTrack(Animation("b", clipB, 1f, 1f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2),
                "All distinct animation clip addresses in the session are loaded once during Prepare.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipA, clipB }),
                "Both accepted clip addresses are held by the loader while the session plays.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertAnimatorOriginal("before first Tick");

            Runner.Tick(0.5f); // t=0.5 -> A active: local 0.5 -> source 0.5 -> x 5
            AssertX(5f, "A t=0.5");
            AssertAnimatorTakenOver("A active");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(1));

            // Crossing t=1.0: settle A at u=1 (x=10), exit A & restore, enter B (local 0 -> clipB x=0), take over again.
            Runner.Tick(0.5f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f).Within(1e-5f));
            AssertX(0f, "A final frame settled then B sampled at local 0 -> clipB x=0");
            AssertAnimatorTakenOver("B active after hand-off");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2), "B creates its own graph on enter.");
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1), "A's graph was destroyed on exit.");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(1));

            Runner.Tick(0.5f); // t=1.5 -> B local 0.5 -> clipB source 0.5 -> x 10
            AssertX(10f, "B t=1.5 (local 0.5, clipB end 20)");
            Runner.Tick(0.25f); // t=1.75 -> B local 0.75 -> clipB source 0.75 -> x 15 (still active)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(15f, "B t=1.75 -> clipB source 0.75 -> x 15");
            Runner.Tick(0.25f); // t=2.0 -> B u=1 settles then exits; natural completion, Animator restored
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after both nodes: original controller restored");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2),
                "Each accepted address is released once when the session ends.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty, "Both accepted addresses were removed from the loader at session end.");

            // Replay works after the natural completion.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(4), "Replay loads both clips again for the fresh session.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipA, clipB }));
            Runner.Tick(0.25f); // A local 0.25 -> x 2.5
            AssertX(2.5f, "replay A t=0.25");
            AssertAnimatorTakenOver("replay A");
            Runner.Stop();
            AssertAnimatorOriginal("after replay Stop");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(4), "One release per accepted address per session (A and B, twice).");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
        }

        [Test]
        public void ActLoop_RewindsAnimationGraphPerRound_AndRestoresOnStop()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            AddTrack(Animation("loop", clipPath, 0f, 0.5f, loop: true)); // node loop=true; D=1 -> rate = 2
            Runner.Loop = true;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Runner.Tick(0.25f); // round 1 t=0.25 -> local 0.25 -> source 0.5 -> x 5
            AssertX(5f, "round 1 t=0.25");
            AssertAnimatorTakenOver("round 1 active");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));

            Runner.Tick(0.2f); // round 1 t=0.45 -> local 0.45 -> source 0.9 -> x 9 (still active)
            AssertX(9f, "round 1 t=0.45");
            Runner.Tick(0.05f); // round 1 t=0.5 -> end: settle (source 1.0 mod 1 = 0), exit, rewind to 0
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "Loop keeps playing after rewinding.");
            Assert.That(Runner.CurrentTime, Is.Zero);
            AssertAnimatorOriginal("after round rewind the exited node has restored the Animator");
            // Post-exit value belongs to the restored original controller (re-bound); the wrap itself is verified
            // mid-interval in Loop_WrapsModuloNaturalDuration_AtEndAndMidNode.
            Assert.That(Target.transform.localPosition.x, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);

            Runner.Tick(0.25f); // round 2 enters again: source 0.5 -> x 5
            AssertX(5f, "round 2 t=0.25");
            AssertAnimatorTakenOver("round 2 active");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2), "A fresh graph is created on re-enter after the loop rewind.");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(1));

            Runner.Stop();
            AssertAnimatorOriginal("Stop mid round 2 restores the original Animator");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(ActAnimationNode.DiagnosticGraphsDestroyed));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1), "Loop rounds do not reload the clip.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1), "Loop rounds do not re-release the clip.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
        }

        [Test]
        public void TwoRunners_SameAsset_KeepIndependentAnimatorSessions()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            AddTrack(Animation("anim", clipPath, 0f, 1f));

            var runner2 = NewTrackedRunner("Act07_SecondRunner", out var go2);
            var loader2 = SpawnTestLoader();
            runner2.SetAssetLoader(loader2);
            var animator2 = go2.AddComponent<Animator>();
            animator2.runtimeAnimatorController = OriginalController;
            animator2.enabled = false;
            animator2.applyRootMotion = true;
            animator2.cullingMode = AnimatorCullingMode.CullUpdateTransforms;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(runner2.Play(Asset), Is.True, Describe(runner2.Problems));
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));
            Assert.That(loader2.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2), "Each runner loads the clip in its own session.");

            Runner.Tick(0.25f);
            runner2.Tick(0.25f);
            AssertX(2.5f, "runner 1 t=0.25");
            AssertXOf(go2, 2.5f, "runner 2 t=0.25");
            AssertAnimatorTakenOver("runner 1 active");
            Assert.That(animator2.runtimeAnimatorController, Is.Null);
            Assert.That(animator2.enabled, Is.True);

            // Advance only runner 1; runner 2 stays at its own time/value.
            Runner.Tick(0.25f); // t=0.5 -> x 5
            AssertX(5f, "runner 1 t=0.5");
            AssertXOf(go2, 2.5f, "runner 2 untouched at t=0.25");

            Runner.Stop();
            AssertAnimatorOriginal("runner 1 restored");
            Assert.That(animator2.runtimeAnimatorController, Is.Null, "Stopping runner 1 must not restore runner 2's Animator.");
            Assert.That(animator2.enabled, Is.True);
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(1), "Only runner 2's graph remains active.");
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1), "Runner 1's graph was destroyed on Stop.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1), "Runner 1's session released its accepted address once.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty, "Runner 1's loader released the clip when runner 1 stopped.");
            Assert.That(loader2.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }),
                "Runner 2's loader is not touched when runner 1 stops.");

            runner2.Tick(0.25f); // t=0.5 -> x 5
            AssertXOf(go2, 5f, "runner 2 t=0.5");
            runner2.Tick(0.25f); // t=0.75 -> source 0.75 -> x 7.5 (still active)
            AssertXOf(go2, 7.5f, "runner 2 t=0.75");
            runner2.Tick(0.25f); // t=1.0 -> end -> natural completion, restored
            Assert.That(runner2.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(animator2.runtimeAnimatorController, Is.SameAs(OriginalController));
            Assert.That(animator2.enabled, Is.False);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2), "Runner 2's natural end released its accepted address once.");
            Assert.That(loader2.GetAllLoadedAssets(), Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2), "Each runner loads in its own session; the shared asset keeps independent state.");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
        }

        // ---------------------------------------------------------------- 防御性边界

        [Test]
        public void Stop_BeforeStart_LeavesUntouchedAnimator_AndReleasesAcceptedClipOnce()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            AddTrack(Animation("later", clipPath, 0.5f, 1f));
            Target.transform.localPosition = new Vector3(3.5f, 0f, 0f); // sentinel: never sampled

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }),
                "The accepted clip is held even though the node has not entered yet.");
            Runner.Tick(0.25f);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero, "The node never entered its interval.");
            AssertAnimatorOriginal("before node start the Animator is untouched");
            Assert.That(Target.transform.localPosition.x, Is.EqualTo(3.5f), "No sampling before the interval.");

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("Stop before start leaves the Animator untouched");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1),
                "A clip accepted during Prepare is released exactly once even if the node never entered.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Runner.Stop();
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1), "Repeated Stop never releases twice.");
        }

        [Test]
        public void Dispose_MidInterval_RestoresAnimator_DestroysGraph_AndReleasesClipOnce()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            AddTrack(Animation("anim", clipPath, 0f, 2f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));
            Runner.Tick(0.5f);
            AssertX(2.5f, "t=0.5");
            AssertAnimatorTakenOver("before dispose");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(1));

            Runner.Dispose();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("Dispose (OnDestroy path) restores the Animator");
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1), "Dispose releases the accepted clip once.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Runner.Dispose();
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1), "Repeated Dispose is idempotent.");
        }

        [Test]
        public void EmptyClip_NaturalDurationZero_IsWarningNotError_AndSamplesZeroSafely()
        {
            // A clip with a single key at t=0 has natural duration 0. Sampling must stay safe (no NaN/division by zero, no throw).
            var emptyPath = CreateTempZeroLengthClip("empty.anim", 5f);
            AddTrack(Animation("empty", emptyPath, 0f, 1f));
            Target.transform.localPosition = new Vector3(3f, 0f, 0f);

            var warnings = 0;
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), Describe(Runner.Problems));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1), "The zero-length real clip asset loads through the fallback loader.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { emptyPath }));
            warnings = Runner.Problems.Count(p => !p.IsError && p.Message.Contains("自然时长为 0"));
            Assert.That(Runner.Problems.Any(p => p.IsError), Is.False, Describe(Runner.Problems));
            Assert.That(warnings, Is.EqualTo(1), "A zero-length clip is a non-blocking warning: " + Describe(Runner.Problems));

            // Play only prepares; the Animator is taken over and sampled on the first Tick.
            Assert.That(Target.transform.localPosition.x, Is.EqualTo(3f).Within(1e-3f), "No sampling before the first Tick.");
            AssertAnimatorOriginal("before the first Tick");
            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertAnimatorTakenOver("zero-length clip still drives the Animator");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));
            // rate = speedMultiplier * D / length = 0 -> source 0; the clip's single key (x=5) is sampled at t=0.
            Assert.That(Target.transform.localPosition.x, Is.EqualTo(5f).Within(1e-3f), "D=0 -> source 0 -> single key x=5; no NaN.");
            Assert.That(float.IsNaN(Target.transform.localPosition.x), Is.False);
            Runner.Tick(0.25f); // t=0.5
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Target.transform.localPosition.x, Is.EqualTo(5f).Within(1e-3f), "D=0 -> source stays 0 at every tick; no NaN.");
            Assert.That(float.IsNaN(Target.transform.localPosition.x), Is.False);
            Runner.Tick(0.25f); // t=0.75
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f); // t=1.0 -> node end
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after zero-length clip node end");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
        }

        [Test]
        public void AnimatorDestroyedAfterPrepare_DisablesOnlyThatNode_WithLocatedNodeError()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            AddTrack(Animation("anim", clipPath, 0f, 1f));
            var failed = 0;
            Runner.Failed += _ => failed++;
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));

            UnityEngine.Object.DestroyImmediate(Animator);
            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "A missing Animator at enter time disables only that node; it is not a global error.");
            Assert.That(failed, Is.Zero);
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                p.NodeId == "anim" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                                p.Message.Contains("Animator")), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero, "No graph may stay alive after the failure.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero,
                "The session is still alive; the accepted clip is released when the session ends.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));

            Runner.Tick(0.75f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "Disabled-only timeline completes at its Duration.");
            Assert.That(failed, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1), "Natural end releases the accepted clip once.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Assert.That(Runner.Problems.Count(p => p.IsError && p.NodeId == "anim" && p.Message.Contains("Animator")), Is.EqualTo(1));
        }
    }
}
