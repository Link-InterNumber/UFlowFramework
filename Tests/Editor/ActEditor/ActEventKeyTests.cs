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
    /// 04 事件键节点接缝：内置「事件 / 事件键」的发现与校验、Enter/Exit/Both 时机、静止不重发、循环每轮触发、
    /// Seek 静默、按 key 订阅/退订与回调期间安全、事件上下文内容。
    /// </summary>
    public class ActEventKeyTests : ActRuntimeTestBase
    {
        private ActAsset _asset;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }
        }

        private static ActEventKeyNode KeyNode(string key, ActEventTrigger trigger, float start, float length, string id = null)
        {
            return new ActEventKeyNode { id = id ?? key + "-node", key = key, trigger = trigger, start = start, length = length };
        }

        private ActTrack Track(params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(_asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            _asset.tracks.Add(track);
            return track;
        }

        private static string Describe(ActEventContext c)
        {
            return c.Key + "|" + c.Phase + "|t=" + ProbeLog.Fmt(c.Time) + "|l=" + ProbeLog.Fmt(c.LocalTime) + "|" + c.NodeId;
        }

        // ---------------------------------------------------------------- 发现与校验

        [Test]
        public void EventKeyNode_IsDiscoveredAsBuiltInEventNode_NotPlayModeOnly()
        {
            var descriptor = ActNodeRegistry.Find(typeof(ActEventKeyNode));
            Assert.That(descriptor, Is.Not.Null, "事件键节点必须被节点库自动发现。");
            Assert.That(descriptor.Category, Is.EqualTo("事件"));
            Assert.That(descriptor.DisplayName, Is.EqualTo("事件键"));
            Assert.That(descriptor.PlayModeOnly, Is.False, "事件键在 EditMode 预览里也可观察。");
            Assert.That(ActNodeRegistry.Categories, Does.Contain("事件"));

            var node = descriptor.CreateNode();
            Assert.That(node, Is.TypeOf<ActEventKeyNode>());
            var keyed = (ActEventKeyNode)node;
            Assert.That(keyed.key, Is.EqualTo(string.Empty));
            Assert.That(keyed.trigger, Is.EqualTo(ActEventTrigger.Enter), "Default trigger is Enter.");
            Assert.That(keyed.id, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void Validate_EmptyOrWhitespaceKey_IsLocatedError_ValidKeysPass()
        {
            foreach (var bad in new[] { null, string.Empty, " ", "\t\n" })
            {
                var node = KeyNode(bad, ActEventTrigger.Enter, 0f, 1f, "bad-key-node");
                Track(node);
                var problems = ActValidator.Validate(_asset);
                Assert.That(problems.Any(p => p.IsError && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                              p.NodeId == "bad-key-node" && p.Message.Contains("key") &&
                                              p.Message.Contains("不能为空")), Is.True,
                    "Empty key must be a located Error for [" + (bad ?? "<null>") + "]: " + DescribeProblems(problems));
                _asset.tracks.Clear();
            }

            foreach (var trigger in new[] { ActEventTrigger.Enter, ActEventTrigger.Exit, ActEventTrigger.Both })
            {
                var node = KeyNode("valid-key", trigger, 0.25f, 1f, "valid-node");
                Track(node);
                var problems = ActValidator.Validate(_asset);
                Assert.That(problems, Is.Empty, DescribeProblems(problems));
                _asset.tracks.Clear();
            }

            var invalidTrigger = KeyNode("ok", (ActEventTrigger)99, 0f, 1f, "bad-trigger");
            Track(invalidTrigger);
            var invalidProblems = ActValidator.Validate(_asset);
            Assert.That(invalidProblems.Any(p => p.IsError && p.NodeId == "bad-trigger" && p.Message.Contains("触发时机")), Is.True,
                DescribeProblems(invalidProblems));
        }

        [Test]
        public void Play_EmptyEventKey_DisablesOnlyThatNode_OtherNodesStillPlay()
        {
            var bad = KeyNode("  ", ActEventTrigger.Enter, 0f, 1f, "empty-key");
            var probe = new KernelProbeNode { id = "probe", tag = "P", start = 0f, length = 1f };
            Track(bad);
            Track(probe);

            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.LastError, Is.Null, "节点局部 Error 不设置 LastError。");
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                p.NodeId == "empty-key" && p.TrackIndex == 0 && p.NodeIndex == 0), Is.True,
                DescribeProblems(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Message.Contains("key") && p.Message.Contains("不能为空")), Is.True,
                DescribeProblems(Runner.Problems));
            Assert.That(probe.CreateRuntimeCalls, Is.EqualTo(1), "只有坏节点被跳过；好节点照常创建运行时。");
            Assert.That(probe.LastRuntime, Is.Not.Null);
            Assert.That(Runner.CurrentTime, Is.Zero);

            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(probe.LastRuntime.EnterCalls, Is.EqualTo(1), "好节点照常进入执行。");
            Assert.That(probe.LastRuntime.TickCalls, Is.EqualTo(1));

            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(probe.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f));

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(Runner.LastError, Is.Null);
        }

        // ---------------------------------------------------------------- 触发时机

        [Test]
        public void EnterTrigger_FiresOnceWhenCrossingStart_NotWhileStatic_NotOnExit()
        {
            Track(KeyNode("go", ActEventTrigger.Enter, 1f, 1f, "go-node"));
            var events = new List<ActEventContext>();
            Runner.Subscribe("go", events.Add);
            Runner.AutoUpdate = false;
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(events, Is.Empty, "Play alone must not fire the enter event.");

            Runner.Tick(0.5f);
            Runner.Tick(0.25f);
            Runner.Tick(0.125f);
            Runner.Tick(0.125f); // t = 1.0: reaches start
            Assert.That(events.Count, Is.EqualTo(1), "Enter fires exactly once when the start boundary is reached.");
            Assert.That(Describe(events[0]), Is.EqualTo("go|Enter|t=1|l=0|go-node"));
            Assert.That(events[0].Runner, Is.SameAs(Runner));
            Assert.That(events[0].Target, Is.SameAs(Target));
            Assert.That(events[0].Key, Is.EqualTo("go"));
            Runner.Tick(0f);
            Runner.Tick(0f);
            Runner.Tick(0.25f);
            Runner.Tick(0.25f);
            Runner.Tick(0f);
            Assert.That(events.Count, Is.EqualTo(1), "Static playhead must not re-fire.");
            Assert.That(Runner.CurrentTime, Is.EqualTo(1.5f));

            Runner.Tick(0.25f);
            Runner.Tick(0.25f); // t = 2.0, end
            Runner.Tick(1f);    // past end, clamped/ignored in Idle
            Assert.That(events.Count, Is.EqualTo(1), "Enter-only node must not fire on exit.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(2f));
        }

        [Test]
        public void FirstFrameAtZero_FiresEnterOnce_AndDoesNotRepeatUntilNextRound()
        {
            Track(KeyNode("start", ActEventTrigger.Enter, 0f, 0.5f, "start-node"));
            var events = new List<ActEventContext>();
            Runner.Subscribe("start", events.Add);
            Runner.Loop = true;
            Assert.That(Runner.Play(_asset), Is.True);

            Runner.Tick(0f);
            Assert.That(events.Count, Is.EqualTo(1));
            Assert.That(Describe(events[0]), Is.EqualTo("start|Enter|t=0|l=0|start-node"));
            Runner.Tick(0f);
            Runner.Tick(0.1f);
            Assert.That(events.Count, Is.EqualTo(1), "Same round: still one event.");

            Runner.Tick(0.4f); // reaches 0.5 (end of round)
            Runner.Tick(0.1f); // next round, t = 0.1 -> entered at 0
            Assert.That(events.Count, Is.EqualTo(2), "Next loop round re-fires the enter event once.");
            Assert.That(Describe(events[1]), Is.EqualTo("start|Enter|t=0|l=0|start-node"));
        }

        [Test]
        public void ExitTrigger_DoesNotFireOnEnter_FiresOnceAtEnd_EvenWhenStepJumpsPastEnd()
        {
            Track(KeyNode("done", ActEventTrigger.Exit, 0.5f, 1.25f, "done-node"));
            var events = new List<ActEventContext>();
            Runner.Subscribe("done", events.Add);
            Assert.That(Runner.Play(_asset), Is.True);

            Runner.Tick(0.5f);  // enter
            Runner.Tick(0.5f);  // t=1.0 inside
            Assert.That(events, Is.Empty, "Exit-only node is silent on enter and while inside.");

            Runner.Tick(5f); // huge step crosses end at 1.75
            Assert.That(events.Count, Is.EqualTo(1));
            Assert.That(Describe(events[0]), Is.EqualTo("done|Exit|t=1.75|l=1.25|done-node"));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1.75f));
            Runner.Tick(0f);
            Runner.Tick(0.5f);
            Assert.That(events.Count, Is.EqualTo(1), "No duplicate exit while static/past the end.");
        }

        [Test]
        public void BothTrigger_FiresEnterThenExitOnceEach_AndStopBeforeEndDoesNotFireExit()
        {
            Track(KeyNode("both", ActEventTrigger.Both, 0.25f, 0.75f, "both-node"));
            var events = new List<ActEventContext>();
            Runner.Subscribe("both", events.Add);
            Assert.That(Runner.Play(_asset), Is.True);

            Runner.Tick(0.25f);
            Assert.That(events.Select(Describe), Is.EqualTo(new[] { "both|Enter|t=0.25|l=0|both-node" }));
            Runner.Tick(0.25f);
            Runner.Tick(0.2f);
            Assert.That(events.Count, Is.EqualTo(1), "No re-fire while inside.");

            Runner.Tick(0.1f); // t=0.8 -> past end 1.0? 0.25+0.75=1.0; at 0.8 still inside
            Runner.Tick(0.25f); // t=1.05 -> crosses end
            Assert.That(events.Select(Describe), Is.EqualTo(new[]
            {
                "both|Enter|t=0.25|l=0|both-node",
                "both|Exit|t=1|l=0.75|both-node"
            }), "Exit is dispatched at the end boundary time with local time = length.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));

            // Stop mid-interval: exit hook runs for cleanup/restore, but the exit trigger point was never reached,
            // so no Exit event is dispatched (events fire only when their trigger point is crossed naturally).
            events.Clear();
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.5f);
            Assert.That(events.Count, Is.EqualTo(1));
            Runner.Stop();
            Assert.That(events.Count, Is.EqualTo(1), "Stop before the end boundary must not synthesize an Exit event.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
        }

        [Test]
        public void ExitTriggerAtDuration_StretchWithoutLoop_StillFiresExitAtEnd()
        {
            Track(KeyNode("end", ActEventTrigger.Both, 0f, 1f, "end-node"));
            var events = new List<ActEventContext>();
            Runner.Subscribe("end", events.Add);
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.4f);
            Runner.Tick(0.6f);
            Assert.That(events.Select(Describe), Is.EqualTo(new[]
            {
                "end|Enter|t=0|l=0|end-node",
                "end|Exit|t=1|l=1|end-node"
            }));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f));
        }

        [Test]
        public void Loop_RefiresEnterAndExitOncePerRound_AndDoesNotAccumulate()
        {
            Track(KeyNode("tick", ActEventTrigger.Both, 0.25f, 0.75f, "loop-node"));
            var events = new List<ActEventContext>();
            Runner.Subscribe("tick", events.Add);
            Runner.Loop = true;
            Assert.That(Runner.Play(_asset), Is.True);

            // One giant step crosses the whole round (duration = 1.0) and enters the next round at t = 0.3.
            Runner.Tick(1.3f);
            Assert.That(events.Select(Describe), Is.EqualTo(new[]
            {
                "tick|Enter|t=0.25|l=0|loop-node",
                "tick|Exit|t=1|l=0.75|loop-node",
                "tick|Enter|t=0.25|l=0|loop-node"
            }), "Round 1 enters/exits once; round 2 enters once; the exit of round 2 has not happened yet.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.3f).Within(1e-4f));

            events.Clear();
            Runner.Tick(1.0f); // 0.3 -> round 2 ends and the remaining 0.3 starts round 3 (enters at 0.25)
            Assert.That(EventList(events), Is.EqualTo("tick|Exit|t=1|l=0.75|loop-node;tick|Enter|t=0.25|l=0|loop-node"),
                "t=" + ProbeLog.Fmt(Runner.CurrentTime));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.3f).Within(1e-4f));

            // Exact round landing: 0.3 -> 1.0 rewinds to 0 without entering until the next advance.
            events.Clear();
            Runner.Tick(0.7f);
            Assert.That(EventList(events), Is.EqualTo("tick|Exit|t=1|l=0.75|loop-node"),
                "after exact landing: t=" + ProbeLog.Fmt(Runner.CurrentTime));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0f).Within(1e-6f));
            Runner.Tick(0.25f);
            Assert.That(EventList(events), Is.EqualTo("tick|Exit|t=1|l=0.75|loop-node;tick|Enter|t=0.25|l=0|loop-node"),
                "after new-round advance: t=" + ProbeLog.Fmt(Runner.CurrentTime));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f).Within(1e-5f));
        }

        private static string EventList(List<ActEventContext> events)
        {
            return string.Join(";", events.Select(Describe));
        }

        [Test]
        public void MultipleNodesOnSameKey_FireInCanonicalOrder_AndDuplicateSubscriptionsInvokeTwice()
        {
            Track(KeyNode("shared", ActEventTrigger.Enter, 0.5f, 0.5f, "t0-late"));
            Track(KeyNode("shared", ActEventTrigger.Enter, 0f, 0.25f, "t1-early"));
            Track(new KernelProbeNode { id = "probe", tag = "P", start = 0f, length = 1f });
            var events = new List<string>();
            Action<ActEventContext> handler = c => events.Add(c.NodeId + ":" + ProbeLog.Fmt(c.Time));
            Runner.Subscribe("shared", handler);
            Runner.Subscribe("shared", handler);
            Assert.That(Runner.Play(_asset), Is.True);

            Runner.Tick(0.6f);
            Assert.That(events, Is.EqualTo(new[]
            {
                "t1-early:0", "t1-early:0", // duplicate subscription fires twice, per subscription
                "t0-late:0.5", "t0-late:0.5"
            }));

            Runner.Unsubscribe("shared", handler); // removes one occurrence only
            events.Clear();
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.6f);
            Assert.That(events, Is.EqualTo(new[] { "t1-early:0", "t0-late:0.5" }));

            Runner.Unsubscribe("shared", handler);
            events.Clear();
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.6f);
            Assert.That(events, Is.Empty, "After the last unsubscribe no handler is called.");
        }

        // ---------------------------------------------------------------- Seek 静默

        [Test]
        public void RunnerSeek_IsSilentByDefault_AndContinuesWithoutRefiringCrossedKeys()
        {
            Track(KeyNode("a", ActEventTrigger.Both, 0f, 0.5f, "a-node"));
            Track(KeyNode("b", ActEventTrigger.Both, 0.75f, 0.75f, "b-node"));
            var events = new List<string>();
            Runner.Subscribe("a", c => events.Add(Describe(c)));
            Runner.Subscribe("b", c => events.Add(Describe(c)));
            Assert.That(Runner.Play(_asset), Is.True);

            Assert.That(Runner.Seek(0.6f), Is.True);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.6f));
            Assert.That(events, Is.Empty, "Seek must not dispatch event-key callbacks by default.");

            // Continue forward from 0.6: 'a' exited at 0.5 during rebuild and must not re-fire; 'b' enters at 0.75.
            Runner.Tick(0.2f); // t = 0.8
            Assert.That(events, Is.EqualTo(new[] { "b|Enter|t=0.75|l=0|b-node" }));

            // Backward seek is silent again; replay crosses 'b' end and 'a' exit naturally.
            events.Clear();
            Assert.That(Runner.Seek(0.2f), Is.True);
            Assert.That(events, Is.Empty);
            Runner.Tick(0.4f); // t=0.6 -> crosses a exit at 0.5
            Runner.Tick(0.3f); // t=0.9 -> entered b at 0.75
            Assert.That(events, Is.EqualTo(new[]
            {
                "a|Exit|t=0.5|l=0.5|a-node",
                "b|Enter|t=0.75|l=0|b-node"
            }), "Natural advance from a rebuilt state fires each crossed trigger exactly once.");

            // Explicit dispatch on seek is opt-in, rebuilds from 0 and dispatches every crossed boundary in time order
            // (including enters at their start boundaries — a's start is 0, b's start is 0.75).
            events.Clear();
            Assert.That(Runner.Seek(1.0f, true), Is.True);
            Assert.That(events, Is.EqualTo(new[]
            {
                "a|Enter|t=0|l=0|a-node",
                "a|Exit|t=0.5|l=0.5|a-node",
                "b|Enter|t=0.75|l=0|b-node"
            }));
        }

        [Test]
        public void Seek_SilentDuringPausedState_KeepsPaused_AndAStaticPlayheadNeverRefires()
        {
            Track(KeyNode("k", ActEventTrigger.Both, 0.25f, 0.5f, "k-node"));
            var events = new List<string>();
            Runner.Subscribe("k", c => events.Add(Describe(c)));
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.1f);
            Runner.Pause();
            Assert.That(Runner.Seek(0.5f), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Paused));
            Assert.That(events, Is.Empty);
            Runner.Tick(1f); // paused: ignored
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f));
            Assert.That(events, Is.Empty);
            Runner.Resume();
            Runner.Tick(0.3f); // crosses exit at 0.75
            Assert.That(events, Is.EqualTo(new[] { "k|Exit|t=0.75|l=0.5|k-node" }));
        }

        // ---------------------------------------------------------------- 订阅安全

        [Test]
        public void SubscribeMutationsDuringDispatch_AreSafeAndAffectOnlyLaterDispatches()
        {
            Track(KeyNode("k", ActEventTrigger.Enter, 0f, 0.5f, "k-node"));
            Runner.Loop = true;
            var calls = new List<string>();
            Action<ActEventContext> late = c => calls.Add("late");
            Action<ActEventContext> replacement = c => calls.Add("replacement");
            Action<ActEventContext> first = null;
            Action<ActEventContext> second = null;
            first = c =>
            {
                calls.Add("first");
                // Mutate subscriptions while the snapshot is being dispatched.
                Runner.Unsubscribe("k", first);
                Runner.Unsubscribe("k", second);
                Runner.Subscribe("k", replacement);
                Runner.Subscribe("k", late);
            };
            second = c => calls.Add("second");
            Runner.Subscribe("k", first);
            Runner.Subscribe("k", second);

            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0f);
            Assert.That(calls, Is.EqualTo(new[] { "first", "second" }),
                "Handlers removed during dispatch still complete the current snapshot; new ones do not run this round.");

            calls.Clear();
            Runner.Tick(0.5f); // end of round -> loop rewind
            Runner.Tick(0f);   // next round enter
            Assert.That(calls, Is.EqualTo(new[] { "replacement", "late" }),
                "Only the mutations take effect from the next dispatch.");

            // Unsubscribing everything (including during a dispatch) must leave playback healthy.
            Runner.Subscribe("k", first);
            Runner.Subscribe("k", second);
            calls.Clear();
            Runner.Tick(0.5f);
            Runner.Tick(0f);
            Assert.That(calls, Is.EqualTo(new[] { "replacement", "late", "first", "second" }));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
        }

        [Test]
        public void Unsubscribe_IsSafeOutsideDispatch_ForUnknownHandlersAndKeys()
        {
            Track(KeyNode("k", ActEventTrigger.Enter, 0f, 0.5f, "k-node"));
            var calls = 0;
            Action<ActEventContext> handler = c => calls++;
            Runner.Unsubscribe("missing", handler);
            Runner.Unsubscribe("k", handler);
            Runner.Subscribe("k", handler);
            Runner.Subscribe("k", handler);
            Runner.Unsubscribe("k", handler);
            Runner.Unsubscribe("k", handler);
            Runner.Unsubscribe("k", handler);
            Runner.Unsubscribe("k", new Action<ActEventContext>(c => { }));

            Assert.Throws<ArgumentException>(() => Runner.Subscribe(null, handler));
            Assert.Throws<ArgumentException>(() => Runner.Subscribe(string.Empty, handler));
            Assert.Throws<ArgumentNullException>(() => Runner.Subscribe("k", null));
            Assert.Throws<ArgumentException>(() => Runner.Unsubscribe("", handler));
            Assert.Throws<ArgumentNullException>(() => Runner.Unsubscribe("k", null));

            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0f);
            Assert.That(calls, Is.EqualTo(0), "All subscriptions were removed.");
        }

        [Test]
        public void EventRaised_ReceivesEveryDispatchedEvent_IncludingUnsubscribedKeys_AndCanUnsubscribeSafely()
        {
            Track(KeyNode("lonely", ActEventTrigger.Enter, 0f, 0.5f, "lonely-node"));
            Track(KeyNode("known", ActEventTrigger.Both, 0.25f, 0.25f, "known-node"));
            var raised = new List<string>();
            var keyed = new List<string>();
            Runner.EventRaised += c => raised.Add(Describe(c));
            Runner.Subscribe("known", c => keyed.Add(Describe(c)));
            Assert.That(Runner.Play(_asset), Is.True);

            Runner.Tick(1f);
            Assert.That(keyed, Is.EqualTo(new[]
            {
                "known|Enter|t=0.25|l=0|known-node",
                "known|Exit|t=0.5|l=0.25|known-node"
            }));
            Assert.That(raised, Is.EqualTo(new[]
            {
                "lonely|Enter|t=0|l=0|lonely-node",
                "known|Enter|t=0.25|l=0|known-node",
                "known|Exit|t=0.5|l=0.25|known-node"
            }), "EventRaised sees every key in dispatch order, keyed subscribers first.");

            // Removing an EventRaised handler during dispatch is safe.
            raised.Clear();
            Action<ActEventContext> once = null;
            once = c =>
            {
                raised.Add("once:" + c.Key);
                Runner.EventRaised -= once;
            };
            Runner.EventRaised += once;
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(1f);
            Assert.That(raised.Count(e => e.StartsWith("once:", StringComparison.Ordinal)), Is.EqualTo(1),
                "Unsubscribing inside a handler stops delivery from the next dispatch (snapshot semantics).");
            Assert.That(raised.Count(e => e.StartsWith("lonely|", StringComparison.Ordinal) ||
                                          e.StartsWith("known|", StringComparison.Ordinal)), Is.EqualTo(3),
                "The pre-existing EventRaised handler still receives all three events: " + string.Join(";", raised));
        }

        [Test]
        public void EventKeyNode_DoesNotMutateNodeData_DuringPlayAndLoop()
        {
            var node = KeyNode("k", ActEventTrigger.Both, 0.1f, 0.2f, "immutable");
            Track(node);
            Runner.Loop = true;
            Runner.Subscribe("k", _ => { });
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.35f);
            Runner.Tick(0.35f);
            Runner.Seek(0.15f);
            Runner.Stop();

            Assert.That(node.key, Is.EqualTo("k"));
            Assert.That(node.trigger, Is.EqualTo(ActEventTrigger.Both));
            Assert.That(node.start, Is.EqualTo(0.1f));
            Assert.That(node.length, Is.EqualTo(0.2f));
            Assert.That(node.id, Is.EqualTo("immutable"));
            Assert.That(_asset.tracks[0].nodes[0], Is.SameAs(node));
        }

        [Test]
        public void EventContext_CarriesKernelRound_EndExitStaysInOldRound_EnterAfterRewindInNextRound()
        {
            Track(KeyNode("k", ActEventTrigger.Both, 0.2f, 0.2f, "k-node"));
            var events = new List<ActEventContext>();
            Runner.EventRaised += c => events.Add(c);
            Runner.Loop = true;
            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));

            Runner.Tick(0.25f); // round 1: 0 -> 0.25, Enter@0.2
            Runner.Tick(0.30f); // 0.25 -> 0.55: Exit@0.4 (round 1), rewind, t=0.15 (round 2)
            Runner.Tick(0.25f); // round 2: 0.15 -> 0.40, Enter@0.2 + Exit@0.4, round end -> rewind to 0
            Runner.Tick(0.25f); // round 3: 0 -> 0.25, Enter@0.2
            Runner.Stop();

            Assert.That(events.Count, Is.EqualTo(5), Describe(events));
            Assert.That(events.ConvertAll(c => c.Phase + "@" + ProbeLog.Fmt(c.Time) + " r" + c.Round).ToArray(),
                Is.EqualTo(new[]
                {
                    "Enter@0.2 r1",
                    "Exit@0.4 r1",
                    "Enter@0.2 r2",
                    "Exit@0.4 r2",
                    "Enter@0.2 r3"
                }),
                "An End-time Exit belongs to the round being ended; an Enter after the rewind belongs to the next round.");
            Assert.That(Runner.CurrentTime, Is.EqualTo(0f), "Stop resets the playhead.");

            // A fresh Play starts a new session: the round counter restarts at 1.
            events.Clear();
            Runner.Loop = false;
            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Runner.Tick(0.25f);
            Assert.That(events.Count, Is.EqualTo(1), Describe(events));
            Assert.That(events[0].Round, Is.EqualTo(1), "Non-loop / fresh session events are round 1.");
        }

        private static string Describe(List<ActEventContext> events)
        {
            var parts = new List<string>();
            for (var i = 0; i < events.Count; i++)
            {
                parts.Add(Describe(events[i]) + "|r" + events[i].Round);
            }

            return string.Join("; ", parts);
        }
    }
}
