using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 「跳过坏节点」契约（task-1）：
    ///  - 节点自身的校验 / 绑定 / 资源 / 运行时错误（<see cref="ActProblemScope.Node"/>）只禁用并跳过该节点，
    ///    其余节点照常真实执行（写目标字段、事件、循环、Seek）；
    ///  - 结构 / 全局（<see cref="ActProblemScope.Act"/>）错误仍阻塞整条 Act（Play 返回 false、State=Error）；
    ///  - 全坏 / 空 Act 安全；被禁用节点不进入活跃集、不调用任何生命周期钩子；
    ///  - 带禁用节点的会话稳态 Tick / Seek 仍保持 0 B 托管分配（硬指标不回归）。
    /// </summary>
    public class ActNodeSkipTests : ActRuntimeTestBase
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

        private void TrackWith(params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(_asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            _asset.tracks.Add(track);
        }

        private static KernelProbeNode Probe(string tag, float start, float length, string id = null)
        {
            return new KernelProbeNode { tag = tag, id = id ?? tag + "-id", start = start, length = length };
        }

        private static bool HasNodeError(IReadOnlyList<ActProblem> problems, string nodeId, string messagePart = null)
        {
            for (var i = 0; i < problems.Count; i++)
            {
                var problem = problems[i];
                if (problem.IsError && problem.Scope == ActProblemScope.Node && problem.NodeId == nodeId &&
                    (messagePart == null || problem.Message.Contains(messagePart)))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasBlockingError(IReadOnlyList<ActProblem> problems)
        {
            for (var i = 0; i < problems.Count; i++)
            {
                if (problems[i].BlocksPlayback)
                {
                    return true;
                }
            }

            return false;
        }

        // ------------------------------------------------------------------ 校验错误：只跳过坏节点

        [Test]
        public void ValidationError_DisablesBadNodeOnly_GoodNodesStillWriteRealTarget()
        {
            var bench = Target.AddComponent<ActBenchTarget>();
            var bad = Probe("BAD", 0f, 1f, "bad-validate");
            bad.validateError = "配置非法：字段缺失";
            var goodA = new WorkProbeNode { id = "good-a", channel = 0, from = 0f, to = 10f, start = 0f, length = 1f };
            var goodB = new WorkProbeNode { id = "good-b", channel = 1, from = 5f, to = 20f, start = 0f, length = 1f };
            TrackWith(bad);
            TrackWith(goodA);
            TrackWith(goodB);

            var failed = 0;
            var completed = 0;
            Runner.Failed += _ => failed++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), DescribeProblems(Runner.Problems));
            Assert.That(Runner.LastError, Is.Null, "节点局部 Error 不设置 LastError。");
            Assert.That(failed, Is.Zero, "节点局部 Error 不触发 Failed。");
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False, DescribeProblems(Runner.Problems));
            Assert.That(HasNodeError(Runner.Problems, "bad-validate", "配置非法"), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "bad-validate" && p.TrackIndex == 0 && p.NodeIndex == 0),
                Is.True, DescribeProblems(Runner.Problems));
            Assert.That(bad.CreateRuntimeCalls, Is.Zero, "校验失败的节点不得调用 CreateRuntime。");
            Assert.That(bad.LastRuntime, Is.Null);

            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "好节点照常播放，整条不进入 Error。");
            Assert.That(bench.values[0], Is.EqualTo(5f).Within(1e-4f), "WorkProbeNode 好节点真实写入目标。");
            Assert.That(bench.values[1], Is.EqualTo(12.5f).Within(1e-4f));
            Assert.That(Runner.Problems.Any(p => p.IsError), Is.True);
            Assert.That(Runner.LastError, Is.Null);

            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "好节点自然播完后照常完成。");
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(bench.values[0], Is.EqualTo(10f).Within(1e-4f));
            Assert.That(bench.values[1], Is.EqualTo(20f).Within(1e-4f));
        }

        [Test]
        public void Compile_DisabledSlotContract_DurationStillCoversDisabledNode_AndItNeverEntersActive()
        {
            // 被禁用节点的 start/length 仍计入 Duration：坏节点 [0.5, 2.5) → Duration = 2.5（好节点只到 0.5）。
            var bad = Probe("BAD", 0.5f, 2f, "bad-slot");
            bad.validateError = "坏节点配置错误";
            var good = Probe("GOOD", 0f, 0.5f, "good-slot");
            TrackWith(bad);
            TrackWith(good);

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasBlockingErrors, Is.False, DescribeProblems(playback));
            Assert.That(playback.HasErrors, Is.True, "HasErrors 语义保持 = 任一 Error。");
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(playback.Duration, Is.EqualTo(2.5f).Within(1e-5f), "Duration 仍按全部节点 end 计算。");

            var badSlot = playback.FindNodeSlot("bad-slot");
            var goodSlot = playback.FindNodeSlot("good-slot");
            Assert.That(badSlot, Is.GreaterThanOrEqualTo(0));
            Assert.That(goodSlot, Is.GreaterThanOrEqualTo(0));
            Assert.That(playback.IsNodeDisabled(badSlot), Is.True);
            Assert.That(playback.IsNodeDisabled(goodSlot), Is.False);
            Assert.That(playback.IsNodeDisabled(-1), Is.False);
            Assert.That(playback.IsNodeDisabled(playback.NodeCount), Is.False);
            Assert.That(playback.IsNodeActive(badSlot), Is.False);
            Assert.That(bad.CreateRuntimeCalls, Is.Zero);

            Assert.That(playback.Prepare(null), Is.True);
            Assert.That(playback.IsPrepared, Is.True);

            playback.Advance(0.25f);
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeActive(goodSlot), Is.True);
            Assert.That(playback.IsNodeActive(badSlot), Is.False, "被禁用节点从不进入活跃集。");
            Assert.That(good.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(good.LastRuntime.TickCalls, Is.EqualTo(1));
            Assert.That(bad.LastRuntime, Is.Null, "被禁用节点没有运行时，也不会被 Enter/Tick。");

            // 越过好节点结束（0.5）与坏节点原本的开始（0.5）/结束（2.5）：ActiveCount 始终 0，没有钩子调用。
            playback.Advance(0.25f); // t = 0.5: good exits
            Assert.That(playback.Time, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(good.LastRuntime.ExitCalls, Is.EqualTo(1));
            playback.Advance(0.0f);
            playback.Advance(2.0f); // t = 2.5 (bad's end), all boundaries skipped
            Assert.That(playback.Time, Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(good.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(playback.Problems.Count(p => p.IsError && p.NodeId == "bad-slot"), Is.EqualTo(1));
        }

        // ------------------------------------------------------------------ CreateRuntime 失败

        [Test]
        public void CreateRuntimeFaults_ThrowReturnNullAndReportedError_DisableOnlyThoseNodes_GoodSiblingRuns()
        {
            var bench = Target.AddComponent<ActBenchTarget>();
            var throwing = Probe("THROW", 0f, 1f, "create-throw");
            throwing.throwOnCreate = true;
            var nullReturn = Probe("NULL", 0f, 1f, "create-null");
            nullReturn.returnNullRuntime = true;
            var reports = Probe("REPORT", 0f, 1f, "create-error");
            reports.createError = "CreateRuntime 报告错误：绑定失败";
            var good = new WorkProbeNode { id = "create-good", channel = 0, from = 0f, to = 10f, start = 0f, length = 1f };
            TrackWith(throwing);
            TrackWith(nullReturn);
            TrackWith(reports);
            TrackWith(good);

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasBlockingErrors, Is.False, DescribeProblems(playback));
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(3));
            foreach (var id in new[] { "create-throw", "create-null", "create-error" })
            {
                var slot = playback.FindNodeSlot(id);
                Assert.That(slot, Is.GreaterThanOrEqualTo(0), id);
                Assert.That(playback.IsNodeDisabled(slot), Is.True, id);
            }

            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("create-good")), Is.False);
            Assert.That(throwing.CreateRuntimeCalls, Is.EqualTo(1), "抛异常的 CreateRuntime 只调用一次。");
            Assert.That(nullReturn.CreateRuntimeCalls, Is.EqualTo(1));
            Assert.That(reports.CreateRuntimeCalls, Is.EqualTo(1));
            Assert.That(reports.LastRuntime, Is.Not.Null);
            Assert.That(reports.LastRuntime.DisposeCalls, Is.EqualTo(1), "报告了 Error 的节点：已创建运行时被立即释放。");
            Assert.That(HasNodeError(playback.Problems, "create-throw", "创建节点运行时异常"), Is.True, DescribeProblems(playback));
            Assert.That(HasNodeError(playback.Problems, "create-null", "返回 null"), Is.True, DescribeProblems(playback));
            Assert.That(HasNodeError(playback.Problems, "create-error", "CreateRuntime 报告错误"), Is.True, DescribeProblems(playback));
            Assert.That(playback.Problems.Any(p => p.NodeId == "create-good" && p.IsError), Is.False,
                "好节点不得被连坐。\n" + DescribeProblems(playback));

            Assert.That(playback.Prepare(null), Is.True);
            Assert.That(playback.IsPrepared, Is.True, DescribeProblems(playback));
            playback.Advance(0.5f);
            Assert.That(bench.values[0], Is.EqualTo(5f).Within(1e-4f), "被禁用节点之外的 WorkProbeNode 仍真实写入目标。");
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeActive(playback.FindNodeSlot("create-good")), Is.True);

            playback.Advance(0.5f);
            Assert.That(bench.values[0], Is.EqualTo(10f).Within(1e-4f));
            Assert.That(playback.ActiveCount, Is.Zero);
        }

        // ------------------------------------------------------------------ Prepare 失败

        [Test]
        public void PrepareFailures_DisableOnlyFailingNodes_AndKeepWaitingForRemainingNodes()
        {
            var slowFail = Probe("SLOWFAIL", 0f, 1f, "slow-fail");
            slowFail.asyncPrepare = true;
            var slowOk = Probe("SLOWOK", 0f, 1f, "slow-ok");
            slowOk.asyncPrepare = true;
            var syncFail = Probe("SYNCFAIL", 0f, 1f, "sync-fail");
            syncFail.prepareError = "同步准备失败：字段缺失";
            var syncThrow = Probe("SYNCTHROW", 0f, 1f, "sync-throw");
            syncThrow.throwOnPrepare = true;
            var good = Probe("GOOD", 0f, 0.5f, "prepare-good");
            TrackWith(slowFail);
            TrackWith(slowOk);
            TrackWith(syncFail);
            TrackWith(syncThrow);
            TrackWith(good);

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasBlockingErrors, Is.False, DescribeProblems(playback));
            Assert.That(playback.DisabledNodeCount, Is.Zero);

            var callbacks = 0;
            var completed = playback.Prepare(_ => callbacks++);
            Assert.That(completed, Is.False, "还有两个异步节点在准备。");
            Assert.That(playback.IsPreparing, Is.True);
            Assert.That(playback.IsPrepared, Is.False);
            Assert.That(callbacks, Is.Zero);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(2), "同步失败 + 同步抛异常的两个节点被禁用。");
            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("sync-fail")), Is.True);
            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("sync-throw")), Is.True);
            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("slow-fail")), Is.False);
            Assert.That(syncFail.LastRuntime.DisposeCalls, Is.EqualTo(1), "准备失败的节点运行时被释放。");
            Assert.That(syncThrow.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(syncFail.LastRuntime.EnterCalls + syncThrow.LastRuntime.EnterCalls, Is.Zero);
            Assert.That(playback.HasBlockingErrors, Is.False);
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(HasNodeError(playback.Problems, "sync-fail", "同步准备失败"), Is.True, DescribeProblems(playback));
            Assert.That(HasNodeError(playback.Problems, "sync-throw", "节点准备异常"), Is.True, DescribeProblems(playback));

            // 异步失败：只禁用该节点，继续等 slowOk（不能 FailPreparing）。
            slowFail.LastRuntime.CompletePrepare(false, "异步准备失败：资源缺失");
            Assert.That(playback.IsPreparing, Is.True, "其他节点仍在准备，不得整体失败。");
            Assert.That(playback.IsPrepared, Is.False);
            Assert.That(callbacks, Is.Zero);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(3));
            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("slow-fail")), Is.True);
            Assert.That(slowFail.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(playback.HasBlockingErrors, Is.False);
            Assert.That(HasNodeError(playback.Problems, "slow-fail", "异步准备失败"), Is.True, DescribeProblems(playback));

            // 剩余节点就绪 → 正常进入 Prepared；被禁用节点永不进入。
            slowOk.LastRuntime.CompletePrepare(true);
            Assert.That(playback.IsPrepared, Is.True, DescribeProblems(playback));
            Assert.That(playback.IsPreparing, Is.False);
            Assert.That(callbacks, Is.EqualTo(1));
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(3));
            Assert.That(slowOk.LastRuntime.EnterCalls, Is.Zero, "Prepare 完成不自动 Enter，由首次求值驱动。");

            playback.Advance(0.25f);
            Assert.That(playback.ActiveCount, Is.EqualTo(2), "只应激活 prepare-good 与 slow-ok。");
            Assert.That(good.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(slowOk.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(slowFail.LastRuntime.EnterCalls, Is.Zero);
            Assert.That(syncFail.LastRuntime.EnterCalls, Is.Zero);
            Assert.That(syncThrow.LastRuntime.EnterCalls, Is.Zero);

            playback.Advance(0.25f); // t = 0.5 → good 退出
            Assert.That(good.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(slowOk.LastRuntime.TickCalls, Is.EqualTo(2));
        }

        [Test]
        public void PrepareFailure_WithRunner_StaysPlaying_FailedNotRaised_AndSiblingEntersOnFirstTick()
        {
            var failing = Probe("FAIL", 0f, 1f, "runner-prepare-fail");
            failing.prepareError = "准备阶段失败：字段缺失";
            var good = Probe("GOOD", 0f, 1f, "runner-prepare-good");
            TrackWith(failing);
            TrackWith(good);

            var failed = 0;
            var started = 0;
            var states = new List<ActRunnerState>();
            Runner.StateChanged += r => states.Add(r.State);
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(_asset), Is.True, "单节点 prepare 失败不再使 Play 返回 false。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), DescribeProblems(Runner.Problems));
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.LastError, Is.Null, "节点局部失败不设置 LastError。");
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing }));
            Assert.That(HasNodeError(Runner.Problems, "runner-prepare-fail", "准备阶段失败"), Is.True,
                DescribeProblems(Runner.Problems));
            Assert.That(failing.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(good.LastRuntime.DisposeCalls, Is.Zero, "好节点的运行时保持存活。");

            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(good.LastRuntime.EnterCalls, Is.EqualTo(1), "其余节点照常真实执行。");
            Assert.That(good.LastRuntime.TickCalls, Is.EqualTo(1));
            Assert.That(failing.LastRuntime.EnterCalls, Is.Zero);
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "runner-prepare-fail" && !p.BlocksPlayback), Is.True);

            Runner.Tick(0.75f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(good.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
        }

        // ------------------------------------------------------------------ 运行期节点异常

        [Test]
        public void RuntimeTickFault_DisablesOnlyThrowingNode_RemainingActiveNodesKeepTicking()
        {
            var a = Probe("A", 0f, 1f);
            a.throwOnTick = true;
            var b = Probe("B", 0f, 1f);
            var c = Probe("C", 0f, 1f);
            TrackWith(a);
            TrackWith(b);
            TrackWith(c);

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasBlockingErrors, Is.False, DescribeProblems(playback));
            Assert.That(playback.Prepare(null), Is.True);

            playback.Advance(0.25f);
            Assert.That(playback.HasRuntimeError, Is.False, "节点异常不再算全局运行期错误。");
            Assert.That(playback.HasBlockingErrors, Is.False);
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("A-id")), Is.True);
            Assert.That(playback.IsNodeActive(playback.FindNodeSlot("A-id")), Is.False);
            Assert.That(playback.ActiveCount, Is.EqualTo(2), "B 与 C 仍活跃（RemoveActive 索引安全）。");

            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.TickCalls, Is.EqualTo(1), "抛异常的那次 Tick 后不再 Tick。");
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1), "活跃节点抛异常时仍尽力 OnExit 一次。");
            Assert.That(a.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.TickCalls, Is.EqualTo(1), "同一帧的其余活跃节点照常 Tick。");
            Assert.That(c.LastRuntime.TickCalls, Is.EqualTo(1));

            var problem = playback.Problems.Last(p => p.IsError && p.NodeId == "A-id");
            Assert.That(problem.Scope, Is.EqualTo(ActProblemScope.Node));
            Assert.That(problem.BlocksPlayback, Is.False);
            Assert.That(problem.TrackIndex, Is.Zero);
            Assert.That(problem.NodeIndex, Is.Zero);
            Assert.That(problem.Message, Does.Contain("OnTick").And.Contain("probe tick boom"));

            // 后续帧：A 不再参与任何钩子；B/C 继续。
            playback.Advance(0.25f);
            Assert.That(a.LastRuntime.TickCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.TickCalls, Is.EqualTo(2));
            Assert.That(c.LastRuntime.TickCalls, Is.EqualTo(2));
            Assert.That(playback.ActiveCount, Is.EqualTo(2));

            playback.Advance(0.5f); // t = 1.0：B、C 正常结算并退出；A 的结束边界被跳过。
            Assert.That(playback.Time, Is.EqualTo(1f));
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(a.LastRuntime.TickCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1), "被禁用节点的结束边界不得再触发 Exit。");
            Assert.That(b.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(c.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(playback.Problems.Count(p => p.IsError), Is.EqualTo(1), "异常只记一条带定位的 Node-scope Error。");
        }

        [Test]
        public void RuntimeEnterFault_DisablesThatNode_OtherNodeAtSameBoundaryStillEntersAndTicks()
        {
            var a = Probe("A", 0f, 1f);
            a.throwOnEnter = true;
            var b = Probe("B", 0f, 1f);
            TrackWith(a);
            TrackWith(b);

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasBlockingErrors, Is.False, DescribeProblems(playback));
            Assert.That(playback.Prepare(null), Is.True);

            playback.Advance(0.25f);
            Assert.That(playback.HasRuntimeError, Is.False);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeActive(playback.FindNodeSlot("B-id")), Is.True);
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.TickCalls, Is.Zero, "OnEnter 抛异常后不得被 Tick。");
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1), "活跃节点抛异常时仍尽力 OnExit。");
            Assert.That(a.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1), "同一时刻的后续节点照常进入。");
            Assert.That(b.LastRuntime.TickCalls, Is.EqualTo(1));
            Assert.That(playback.Problems.Last(p => p.IsError).Message, Does.Contain("OnEnter"));

            playback.Advance(0.25f);
            Assert.That(a.LastRuntime.TickCalls, Is.Zero);
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.TickCalls, Is.EqualTo(2));
            Assert.That(playback.ActiveCount, Is.EqualTo(1));

            playback.Advance(0.5f);
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(b.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1), "被禁用节点的结束边界跳过，不重复 Exit。");
        }

        [Test]
        public void RuntimeExitFault_DisablesThatNode_OtherActiveNodeKeepsPlaying()
        {
            var a = Probe("A", 0f, 0.5f);
            a.throwOnExit = true;
            var b = Probe("B", 0f, 1f);
            TrackWith(a);
            TrackWith(b);

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.Prepare(null), Is.True);

            playback.Advance(0.5f);
            Assert.That(playback.HasRuntimeError, Is.False);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeActive(playback.FindNodeSlot("B-id")), Is.True);
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.TickCalls, Is.EqualTo(1), "t=0.5 时 B 仍被结算。");
            Assert.That(playback.Problems.Last(p => p.IsError).Message, Does.Contain("OnExit"));

            playback.Advance(0.25f);
            Assert.That(b.LastRuntime.TickCalls, Is.EqualTo(2));
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.DisposeCalls, Is.EqualTo(1));

            playback.Advance(0.25f);
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(b.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
        }

        [Test]
        public void RuntimeFixedStepFault_DisablesOnlyThrowingNode_OtherActiveNodeAndPassesStillRun()
        {
            var a = Probe("A", 0f, 1f);
            a.throwOnFixedStep = true;
            var b = Probe("B", 0f, 1f);
            TrackWith(a);
            TrackWith(b);
            var pass = new RecordingPass("fixed-pass");

            // 纯内核（runner: null）：PhysicsStep 的「Runner 必须 Playing」门禁只在有 Runner 时生效。
            using var playback = ActPlayback.Compile(_asset, Target, null, null);
            playback.AddPass(pass);
            Assert.That(playback.Prepare(null), Is.True);
            playback.Advance(0.25f);
            Assert.That(playback.ActiveCount, Is.EqualTo(2));

            playback.PhysicsStep(0.02f);
            Assert.That(playback.HasRuntimeError, Is.False);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(a.LastRuntime.FixedStepCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.FixedStepCalls, Is.EqualTo(1), "本步其余活跃节点仍收到 OnFixedStep。");
            Assert.That(pass.FixedStepCalls, Is.EqualTo(1), "通道 OnFixedStep 仍执行。");
            Assert.That(playback.Problems.Last(p => p.IsError).Message, Does.Contain("OnFixedStep"));

            playback.Advance(0.25f);
            Assert.That(a.LastRuntime.FixedStepCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.TickCalls, Is.EqualTo(2));
            Assert.That(b.LastRuntime.FixedStepCalls, Is.EqualTo(1));
            playback.PhysicsStep(0.02f);
            Assert.That(a.LastRuntime.FixedStepCalls, Is.EqualTo(1), "被禁用节点不再收到物理步。");
            Assert.That(b.LastRuntime.FixedStepCalls, Is.EqualTo(2));
            Assert.That(pass.FixedStepCalls, Is.EqualTo(2));

            playback.Advance(0.5f);
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(b.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
        }

        [Test]
        public void RuntimeRoundResetFault_DisablesOnlyThatNode_OthersResetAndPlayNextRound()
        {
            var a = Probe("A", 0f, 0.5f);
            a.throwOnRoundReset = true;
            var b = Probe("B", 0f, 0.5f);
            TrackWith(a);
            TrackWith(b);

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.Prepare(null), Is.True);
            playback.Advance(0.25f);
            Assert.That(playback.ActiveCount, Is.EqualTo(2));

            playback.RewindRound();
            Assert.That(playback.HasRuntimeError, Is.False);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(a.LastRuntime.RoundResetCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.RoundResetCalls, Is.EqualTo(1), "其余节点的 OnRoundReset 仍执行。");
            Assert.That(b.LastRuntime.DisposeCalls, Is.Zero);
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(playback.Problems.Last(p => p.IsError).Message, Does.Contain("OnRoundReset"));

            playback.Advance(0.25f);
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeActive(playback.FindNodeSlot("B-id")), Is.True);
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(2), "好节点在新一轮照常重新进入。");
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1), "被禁用节点在新一轮不再进入。");
            Assert.That(playback.Problems.Count(p => p.IsError && p.NodeId == "A-id"), Is.EqualTo(1));
        }

        [Test]
        public void RuntimeFault_WithRunner_StaysPlaying_UpdatesProblems_LastErrorNull_AndStopsOnlyBadNode()
        {
            var bad = Probe("BAD", 0f, 1f, "runner-bad-tick");
            bad.throwOnTick = true;
            var good = Probe("GOOD", 0f, 1f, "runner-good-tick");
            TrackWith(bad);
            TrackWith(good);
            var states = new List<ActRunnerState>();
            var failed = 0;
            Runner.StateChanged += r => states.Add(r.State);
            Runner.Failed += _ => failed++;

            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));

            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "节点 Tick 异常不再让 Runner 进入 Error。");
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing }));
            Assert.That(failed, Is.Zero);
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(Runner.Duration, Is.EqualTo(1f));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "runner-bad-tick" && p.Scope == ActProblemScope.Node &&
                                                p.Message.Contains("OnTick")), Is.True,
                "Runner.Problems 在 Playing 中同步新增的节点局部 Error：\n" + DescribeProblems(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            Assert.That(bad.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(bad.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(good.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(good.LastRuntime.TickCalls, Is.EqualTo(1));

            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(bad.LastRuntime.TickCalls, Is.EqualTo(1));
            Assert.That(good.LastRuntime.TickCalls, Is.EqualTo(2));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.75f).Within(1e-5f));

            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "其余节点照常自然播完。");
            Assert.That(good.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(bad.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing, ActRunnerState.Idle }));
            Assert.That(Runner.LastError, Is.Null);
        }

        // ------------------------------------------------------------------ 结构错误仍阻塞

        [Test]
        public void StructuralErrors_StillBlockWholeAct_EvenWithValidSiblings()
        {
            // 1) 同轨道重叠
            var a = Probe("A", 0f, 1f);
            var b = Probe("B", 0.5f, 1f);
            TrackWith(a, b);
            using (var playback = ActPlayback.Compile(_asset, Target, Runner, null))
            {
                Assert.That(playback.HasBlockingErrors, Is.True, DescribeProblems(playback));
                Assert.That(playback.HasErrors, Is.True);
                Assert.That(playback.DisabledNodeCount, Is.Zero);
                Assert.That(playback.Problems.All(p => !p.IsError || p.Scope == ActProblemScope.Act), Is.True,
                    "重叠必须报告为 Act 范围 Error：\n" + DescribeProblems(playback));
                Assert.That(a.CreateRuntimeCalls + b.CreateRuntimeCalls, Is.Zero, "结构错误在任何 CreateRuntime 之前阻塞。");
            }

            Assert.That(Runner.Play(_asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.LastError, Does.Contain("重叠"));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.True);
            Runner.Stop();

            // 2) 重复 id
            _asset.tracks.Clear();
            var dupA = Probe("DUP-A", 0f, 0.5f, "same-id");
            var dupB = Probe("DUP-B", 0f, 0.5f, "same-id");
            TrackWith(dupA);
            TrackWith(dupB);
            Assert.That(Runner.Play(_asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback && p.Message.Contains("id 重复")), Is.True,
                DescribeProblems(Runner.Problems));
            Runner.Stop();

            // 3) 非法时间范围（start < 0 / length < MinLength）
            _asset.tracks.Clear();
            TrackWith(Probe("NEG", -1f, 1f));
            Assert.That(Runner.Play(_asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback && p.Message.Contains("开始时间或时长无效")), Is.True,
                DescribeProblems(Runner.Problems));
            Runner.Stop();

            _asset.tracks.Clear();
            TrackWith(Probe("SHORT", 0f, 0.001f));
            Assert.That(Runner.Play(_asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Runner.Stop();

            // 4) 丢失节点引用（null 节点）→ 结构阻塞
            _asset.tracks.Clear();
            TrackWith(new ActNode[] { null });
            Assert.That(Runner.Play(_asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback && p.Message.Contains("节点引用或类型丢失")), Is.True,
                DescribeProblems(Runner.Problems));
            Runner.Stop();

            // 5) 丢失轨道引用 / 轨道节点列表丢失 → 结构阻塞
            _asset.tracks.Clear();
            _asset.tracks.Add(null);
            Assert.That(Runner.Play(_asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback && p.Message.Contains("轨道引用丢失")), Is.True,
                DescribeProblems(Runner.Problems));
            Runner.Stop();

            _asset.tracks.Clear();
            _asset.tracks.Add(new ActTrack { nodes = null });
            Assert.That(Runner.Play(_asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback && p.Message.Contains("节点列表丢失")), Is.True,
                DescribeProblems(Runner.Problems));
            Runner.Stop();
        }

        [Test]
        public void NodeErrorCoexistingWithStructuralError_BlockingWins_AndNoRuntimeCreated()
        {
            var bad = Probe("BAD", 0f, 1f, "bad-with-structural");
            bad.validateError = "坏节点配置错误";
            var overlap = Probe("OVERLAP", 0.5f, 1f, "overlap-sibling");
            TrackWith(bad, overlap);

            Assert.That(Runner.Play(_asset), Is.False, "结构错误仍阻塞整条。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "bad-with-structural" && !p.BlocksPlayback), Is.True,
                "节点局部 Error 仍被报告：\n" + DescribeProblems(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback && p.Message.Contains("重叠")), Is.True,
                DescribeProblems(Runner.Problems));
            Assert.That(bad.CreateRuntimeCalls + overlap.CreateRuntimeCalls, Is.Zero);
            Assert.That(Runner.LastError, Does.Contain("重叠"), "LastError 摘要优先取真正阻塞的 Act 范围 Error。");
        }

        // ------------------------------------------------------------------ 全坏 / 空 Act 安全

        [Test]
        public void AllNodesBroken_AreAllDisabled_AndTheEmptyPlaybackStillCompletesSafely()
        {
            var validateBad = Probe("V", 0f, 1f, "all-validate");
            validateBad.validateError = "坏节点 A";
            var createBad = Probe("C", 0f, 1f, "all-create");
            createBad.throwOnCreate = true;
            var prepareBad = Probe("P", 0f, 1f, "all-prepare");
            prepareBad.prepareError = "坏节点 P";
            TrackWith(validateBad);
            TrackWith(createBad);
            TrackWith(prepareBad);

            using (var playback = ActPlayback.Compile(_asset, Target, Runner, null))
            {
                Assert.That(playback.HasBlockingErrors, Is.False, DescribeProblems(playback));
                Assert.That(playback.HasErrors, Is.True);
                Assert.That(playback.DisabledNodeCount, Is.EqualTo(2), "校验错误 + CreateRuntime 抛异常在编译期被禁用。");
                Assert.That(playback.Duration, Is.EqualTo(1f));
                Assert.That(playback.Prepare(null), Is.True, "无剩余节点需要准备，准备同步完成。");
                Assert.That(playback.IsPrepared, Is.True, DescribeProblems(playback));
                Assert.That(playback.DisabledNodeCount, Is.EqualTo(3), "prepare 失败的节点也被禁用。");
                Assert.That(playback.ActiveCount, Is.Zero);

                playback.Advance(0.5f);
                Assert.That(playback.ActiveCount, Is.Zero);
                Assert.That(playback.HasRuntimeError, Is.False);
                playback.Advance(0.5f);
                Assert.That(playback.Time, Is.EqualTo(1f));
                Assert.That(playback.ActiveCount, Is.Zero);
                Assert.That(playback.HasRuntimeError, Is.False);
                Assert.That(playback.Problems.Count(p => p.IsError && p.NodeId == "all-prepare"), Is.EqualTo(1));
            }

            // Runner 层：全坏也不进入 Error；照常从 Playing 走到 Idle（Completed）。
            var failed = 0;
            var completed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Completed += _ => completed++;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "全坏会话仍按 Duration 安全播完。");
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(Runner.LastError, Is.Null);

            // 空 Act 仍安全：Play 内同步完成回 Idle。
            var empty = ActAsset.CreateNew();
            try
            {
                completed = 0;
                Assert.That(Runner.Play(empty), Is.True);
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
                Assert.That(completed, Is.EqualTo(1));
                Assert.That(Runner.Problems, Is.Empty);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(empty);
            }
        }

        [Test]
        public void AllNodesThrowAtRuntime_AreDisabled_AndStaySafeThroughLoopAndSeek()
        {
            var a = Probe("A", 0f, 0.5f);
            a.throwOnEnter = true;
            var b = Probe("B", 0f, 0.5f);
            b.throwOnTick = true;
            TrackWith(a);
            TrackWith(b);

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.Prepare(null), Is.True);
            playback.Advance(0.25f);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(2));
            Assert.That(playback.ActiveCount, Is.Zero, "全部节点都被禁用后活跃集为空、不抛异常。");
            Assert.That(playback.HasRuntimeError, Is.False);

            // Rewind / Seek 在有全禁用节点时依然安全：无钩子、不崩溃、不新增 Error。
            var errorsBefore = playback.Problems.Count(p => p.IsError);
            playback.RewindRound();
            Assert.That(playback.Seek(0.25f), Is.True);
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(playback.Problems.Count(p => p.IsError), Is.EqualTo(errorsBefore));

            playback.Advance(0.5f);
            Assert.That(playback.Time, Is.EqualTo(0.5f));
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.TickCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.DisposeCalls, Is.EqualTo(1));
        }

        // ------------------------------------------------------------------ 0 B 稳态不回归

        [Test]
        public void DisabledNodeSession_SteadyTicksAndSeek_AllocateZeroManagedBytes()
        {
            for (var i = 0; i < 100; i++)
            {
                TrackWith(new CountingProbeNode { id = "ok-" + i, start = 0f, length = 10f });
            }

            var badValidate = Probe("BAD-V", 0f, 10f, "zero-bad-validate");
            badValidate.validateError = "坏节点（校验）";
            badValidate.log = false;
            var badCreate = Probe("BAD-C", 0f, 10f, "zero-bad-create");
            badCreate.throwOnCreate = true;
            badCreate.log = false;
            TrackWith(badValidate);
            TrackWith(badCreate);

            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.Problems.Count(p => p.IsError) + Runner.Problems.Count(p => !p.IsError), Is.GreaterThanOrEqualTo(2));

            // 预热：进入 100 个活跃节点并稳定若干帧。
            Runner.Tick(0.01f);
            for (var i = 0; i < 50; i++)
            {
                Runner.Tick(0.001f);
            }

            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 200; i++)
            {
                Runner.Tick(0.001f);
            }

            var tickAllocated = GC.GetAllocatedBytesForCurrentThread() - before;

            var seekOk = true;
            before = GC.GetAllocatedBytesForCurrentThread();
            seekOk = Runner.Seek(1.0f) && seekOk;
            seekOk = Runner.Seek(0.05f) && seekOk;
            seekOk = Runner.Seek(0.5f) && seekOk;
            var seekAllocated = GC.GetAllocatedBytesForCurrentThread() - before;

            var stateAfter = Runner.State;
            var activeAfter = Runner.CurrentTime;
            Runner.Stop();

            Assert.That(seekOk, Is.True);
            Assert.That(stateAfter, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(activeAfter, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(tickAllocated, Is.EqualTo(0L), "带禁用节点的稳态 Tick 仍必须 0 B。");
            Assert.That(seekAllocated, Is.EqualTo(0L), "带禁用节点的 Seek 仍必须 0 B。");
        }
    }
}
