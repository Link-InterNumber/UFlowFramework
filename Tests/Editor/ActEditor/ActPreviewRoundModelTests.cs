using System;
using NUnit.Framework;
using PowerCellStudio.Editor.Act;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 预览轮次纯状态模型的 NUnit 测试源（staging 稿，未编译、未运行；待 07／09 迁入既有 EditMode 测试程序集后编译并实跑）。
    /// 只依赖 NUnit、System 与生产类型，不引用任何引擎、编辑器或 UI 库类型。
    /// 每个用例都通过模型公开动作/通知驱动，断言具体决策类别、按序命令、前后状态与本轮/基线是否保留。
    /// Source-only NUnit tests for the pure preview-round policy model; compiled and run after 07/09 integrate it.
    /// </summary>
    [TestFixture]
    public sealed class ActPreviewRoundModelTests
    {
        private const string ActA = "ActA";
        private const string ActB = "ActB";
        private const string TargetA = "TargetA";
        private const string TargetB = "TargetB";

        // ---- 测试辅助 ---------------------------------------------------------

        private static ActPreviewRoundModel NewModel(string actToken = ActA, bool sceneActive = true)
        {
            return new ActPreviewRoundModel(actToken, sceneActive);
        }

        private static ActPreviewRoundModel PlayingModel(
            string targetToken = TargetA,
            string actToken = ActA,
            bool sceneActive = true)
        {
            var model = NewModel(actToken, sceneActive);
            var select = model.SelectTarget(targetToken);
            Assert.That(select.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted), "测试前置：选择有效目标应成功。");
            Assert.That(select.Commands, Is.Empty, "测试前置：空闲选目标不应产生任何命令。");
            var play = model.Play();
            Assert.That(play.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted), "测试前置：首次有效播放应被接受。");
            Assert.That(
                play.Commands,
                Is.EqualTo(new[] { ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound }),
                "测试前置：首次播放应先取基线再开轮。");
            Assert.That(model.IsRoundOpen, Is.True, "测试前置：应有一轮未结束的预览。");
            Assert.That(model.HasBaseline, Is.True, "测试前置：本轮应保留原基线。");
            Assert.That(model.RoundSerial, Is.EqualTo(1), "测试前置：首个轮次序号应为 1。");
            return model;
        }

        private static void AssertCommands(ActPreviewRoundDecision decision, params ActPreviewRoundCommand[] expected)
        {
            Assert.That(decision.Commands, Is.EqualTo(expected));
        }

        private static void AssertNoCommands(ActPreviewRoundDecision decision)
        {
            Assert.That(decision.Commands, Is.Empty);
        }

        private static void AssertRejectedNoSideEffects(ActPreviewRoundDecision decision, ActPreviewRoundModel model)
        {
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Rejected));
            Assert.That(decision.IsRejected, Is.True);
            AssertNoCommands(decision);
            Assert.That(decision.Reason, Is.Not.Null.And.Not.Empty);
            Assert.That(decision.After, Is.EqualTo(decision.Before), "被拒绝的动作不得改变任何状态。");
            Assert.That(model.State, Is.EqualTo(decision.Before), "被拒绝的动作不得改变模型状态。");
        }

        private static void AssertUnchangedNoSideEffects(ActPreviewRoundDecision decision, ActPreviewRoundModel model)
        {
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Unchanged));
            Assert.That(decision.IsUnchanged, Is.True);
            AssertNoCommands(decision);
            Assert.That(decision.Reason, Is.Not.Null.And.Not.Empty);
            Assert.That(decision.After, Is.EqualTo(decision.Before), "幂等空操作不得改变任何状态。");
            Assert.That(model.State, Is.EqualTo(decision.Before), "幂等空操作不得改变模型状态。");
        }

        private static void AssertNoCaptureOrRestore(ActPreviewRoundDecision decision)
        {
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False, "不得重取基线。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "不得还原本轮目标。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.EndRound), Is.False, "不得结束本轮。");
        }

        // =====================================================================
        // 一、空闲与首次有效动作
        // =====================================================================

        [Test]
        public void NewModel_StartsIdleWithoutTargetOrBaseline()
        {
            var model = NewModel();

            Assert.That(model.Domain, Is.EqualTo(ActPreviewDomain.EditMode));
            Assert.That(model.IsDedicatedSceneActive, Is.True);
            Assert.That(model.ActToken, Is.EqualTo(ActA));
            Assert.That(model.TargetToken, Is.Null);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(model.RoundSerial, Is.EqualTo(0));
            Assert.That(model.State.IsIdle, Is.True);
            Assert.That(model.State.IsCompletedRound, Is.False);
        }

        [Test]
        public void SelectTarget_WhileIdle_OnlyChangesTargetWithoutBaselineOrCommands()
        {
            var model = NewModel();

            var decision = model.SelectTarget(TargetA);

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.SelectTarget));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertNoCommands(decision);
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(0));
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False, "空闲选目标不得取基线。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.StartRound), Is.False, "空闲选目标不得开轮。");
        }

        [TestCase((string)null)]
        [TestCase("")]
        [TestCase("   ")]
        public void SelectTarget_WithBlankToken_ThrowsAndLeavesStateUnchanged(string targetToken)
        {
            var model = PlayingModel(TargetA);
            var before = model.State;

            Assert.Throws<ArgumentException>(() => model.SelectTarget(targetToken));

            Assert.That(model.State, Is.EqualTo(before));
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
        }

        [Test]
        public void Play_FirstValidAction_CapturesBaselineBeforeStartingRound()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.Play();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(decision.Commands[0], Is.EqualTo(ActPreviewRoundCommand.CaptureBaseline), "必须先取基线，再开轮/首次写入。");
            Assert.That(decision.Commands[1], Is.EqualTo(ActPreviewRoundCommand.StartRound));
            Assert.That(decision.After.IsRoundOpen, Is.True);
            Assert.That(decision.After.HasBaseline, Is.True);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
        }

        [Test]
        public void Scrub_FirstValidAction_CapturesBaselineBeforeStartingPausedRound()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.Scrub();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(decision.Commands[0], Is.EqualTo(ActPreviewRoundCommand.CaptureBaseline), "有效擦洗也必须先取基线再写入/求值。");
            Assert.That(decision.After.IsRoundOpen, Is.True);
            Assert.That(decision.After.HasBaseline, Is.True);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
        }

        [Test]
        public void Play_WithoutTarget_IsRejectedWithoutStartingRound()
        {
            var model = NewModel();

            var decision = model.Play();

            AssertRejectedNoSideEffects(decision, model);
            Assert.That(model.TargetToken, Is.Null);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void Scrub_WithoutTarget_IsRejectedWithoutStartingRound()
        {
            var model = NewModel();

            var decision = model.Scrub();

            AssertRejectedNoSideEffects(decision, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void Play_WithoutAct_IsRejectedWithoutStartingRound()
        {
            var model = NewModel(null);
            model.SelectTarget(TargetA);

            var decision = model.Play();

            AssertRejectedNoSideEffects(decision, model);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA), "无 Act 被拒绝不应清掉目标。");
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void Scrub_WithoutAct_IsRejectedWithoutStartingRound()
        {
            var model = NewModel(null);
            model.SelectTarget(TargetA);

            var decision = model.Scrub();

            AssertRejectedNoSideEffects(decision, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void Play_WhenGateBlocked_IsRejectedWithoutStartingRound()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.Play(ActPreviewActionGate.Blocked("校验存在错误"));

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Rejected));
            AssertNoCommands(decision);
            Assert.That(decision.Reason, Is.EqualTo("校验存在错误"));
            Assert.That(decision.After, Is.EqualTo(decision.Before));
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(model.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void Scrub_WhenGateBlocked_IsRejectedWithoutStartingRound()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.Scrub(ActPreviewActionGate.Blocked("当前 Act 没有可擦洗内容"));

            AssertRejectedNoSideEffects(decision, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void SelectTarget_WhenDedicatedSceneInactive_IsRejected()
        {
            var model = NewModel(ActA, false);

            var decision = model.SelectTarget(TargetA);

            AssertRejectedNoSideEffects(decision, model);
            Assert.That(model.TargetToken, Is.Null);
            Assert.That(model.IsRoundOpen, Is.False);
        }

        [Test]
        public void Play_WhenDedicatedSceneInactive_IsRejectedWithoutStartingRound()
        {
            var model = NewModel(ActA, false);

            var decision = model.Play();

            AssertRejectedNoSideEffects(decision, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
        }

        // =====================================================================
        // 二、保持本轮：暂停、继续、调速、切循环、擦洗、循环回绕
        // =====================================================================

        [Test]
        public void Pause_WhilePlaying_KeepsRoundAndBaseline()
        {
            var model = PlayingModel();

            var decision = model.Pause();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(decision);
            Assert.That(decision.After.IsRoundOpen, Is.True);
            Assert.That(decision.After.HasBaseline, Is.True);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void Resume_WhilePaused_KeepsRoundAndBaseline()
        {
            var model = PlayingModel();
            model.Pause();

            var decision = model.Resume();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(decision);
            Assert.That(decision.After.IsRoundOpen, Is.True);
            Assert.That(decision.After.HasBaseline, Is.True);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void Play_WhilePaused_ResumesWithoutRecapturingRestoringOrZeroing()
        {
            var model = PlayingModel();
            model.Pause();

            var decision = model.Play();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(decision);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.ResetTimeToZero), Is.False, "暂停后继续不应把时间归零。");
            Assert.That(decision.After.IsRoundOpen, Is.True);
            Assert.That(decision.After.HasBaseline, Is.True);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void Pause_WhileIdle_IsUnchangedNoOpWithoutBaseline()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.Pause();

            AssertUnchangedNoSideEffects(decision, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void Pause_Repeatedly_IsIdempotentNoOp()
        {
            var model = PlayingModel();
            var first = model.Pause();
            Assert.That(first.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));

            var second = model.Pause();

            AssertUnchangedNoSideEffects(second, model);
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
        }

        [Test]
        public void Resume_WhileIdle_IsUnchangedNoOpWithoutBaseline()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.Resume();

            AssertUnchangedNoSideEffects(decision, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
        }

        [Test]
        public void Resume_WhilePlaying_IsUnchangedNoOp()
        {
            var model = PlayingModel();

            var decision = model.Resume();

            AssertUnchangedNoSideEffects(decision, model);
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
        }

        [Test]
        public void SetSpeed_WhileRoundOpen_KeepsRoundAndBaseline()
        {
            var model = PlayingModel();

            var decision = model.SetSpeed(2.5f);

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.SetSpeed));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(decision);
            Assert.That(decision.After.IsRoundOpen, Is.True);
            Assert.That(decision.After.HasBaseline, Is.True);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void SetLoop_WhileRoundOpen_KeepsRoundAndBaseline()
        {
            var model = PlayingModel();

            var decision = model.SetLoop(true);

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.SetLoop));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(decision);
            Assert.That(decision.After.IsRoundOpen, Is.True);
            Assert.That(decision.After.HasBaseline, Is.True);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void SetSpeedAndLoop_WhileIdle_DoNotStartRoundOrCaptureBaseline()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var speed = model.SetSpeed(2f);
            var loop = model.SetLoop(true);

            AssertUnchangedNoSideEffects(speed, model);
            AssertUnchangedNoSideEffects(loop, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void Scrub_WhilePlaying_KeepsRoundAndBaseline()
        {
            var model = PlayingModel();

            var decision = model.Scrub();

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.Scrub));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(decision);
            Assert.That(decision.After.IsRoundOpen, Is.True);
            Assert.That(decision.After.HasBaseline, Is.True);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void Scrub_WhilePaused_KeepsRoundAndBaseline()
        {
            var model = PlayingModel();
            model.Pause();

            var decision = model.Scrub();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(decision);
            Assert.That(decision.After.IsRoundOpen, Is.True);
            Assert.That(decision.After.HasBaseline, Is.True);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void LoopWrap_WhilePlaying_KeepsRoundAndBaseline()
        {
            var model = PlayingModel();

            var decision = model.NotifyLoopWrapped(1);

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.LoopWrapped));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(decision);
            Assert.That(decision.After.IsRoundOpen, Is.True);
            Assert.That(decision.After.HasBaseline, Is.True);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
        }

        // =====================================================================
        // 三、自然播完、失败与完成态再次播放
        // =====================================================================

        [Test]
        public void NotifyPlaybackCompleted_WhilePlaying_MarksCompletedButKeepsRoundOpenAndBaseline()
        {
            var model = PlayingModel();

            var decision = model.NotifyPlaybackCompleted(1);

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.PlaybackCompleted));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(decision);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.ResetTimeToZero), Is.False, "自然播完停在末帧，不应归零时间。");
            Assert.That(decision.After.IsRoundOpen, Is.True, "自然播完后本轮仍未结束。");
            Assert.That(decision.After.HasBaseline, Is.True, "自然播完后原基线仍保留。");
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed));
            Assert.That(decision.After.IsCompletedRound, Is.True);
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void NotifyPlaybackCompleted_Repeatedly_IsIdempotent()
        {
            var model = PlayingModel();
            model.NotifyPlaybackCompleted(1);

            var second = model.NotifyPlaybackCompleted(1);

            AssertUnchangedNoSideEffects(second, model);
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed));
            Assert.That(model.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void NotifyPlaybackCompleted_AfterStop_IsIgnoredWithoutRestore()
        {
            var model = PlayingModel();
            model.Stop();

            var late = model.NotifyPlaybackCompleted(1);

            AssertUnchangedNoSideEffects(late, model);
            Assert.That(late.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void NotifyPlaybackCompleted_FromStaleRoundAfterNewRoundStarted_IsIgnored()
        {
            var model = PlayingModel();
            model.Stop();
            var secondPlay = model.Play();
            Assert.That(secondPlay.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            Assert.That(model.RoundSerial, Is.EqualTo(2));

            var staleCompletion = model.NotifyPlaybackCompleted(1);

            AssertUnchangedNoSideEffects(staleCompletion, model);
            Assert.That(staleCompletion.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.IsRoundOpen, Is.True, "旧轮的迟到播完通知不得结束新轮。");
            Assert.That(model.HasBaseline, Is.True, "旧轮的迟到播完通知不得动新轮基线。");
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing), "新轮应仍在播放。");
            Assert.That(model.RoundSerial, Is.EqualTo(2));
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));

            var realCompletion = model.NotifyPlaybackCompleted(2);
            Assert.That(realCompletion.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            Assert.That(realCompletion.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed));
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
        }

        [Test]
        public void Play_AfterNaturalCompletion_KeepsSameRoundAndBaseline_AndReplaysFromZero()
        {
            var model = PlayingModel();
            var completed = model.NotifyPlaybackCompleted(1);
            Assert.That(completed.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));

            var replay = model.Play();

            Assert.That(replay.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(replay, ActPreviewRoundCommand.KeepRound, ActPreviewRoundCommand.ResetTimeToZero);
            Assert.That(replay.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False, "完成态再次播放不得重取基线。");
            Assert.That(replay.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "完成态再次播放不得还原本轮目标。");
            Assert.That(replay.HasCommand(ActPreviewRoundCommand.EndRound), Is.False);
            Assert.That(replay.After.IsRoundOpen, Is.True);
            Assert.That(replay.After.HasBaseline, Is.True);
            Assert.That(replay.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(replay.After.RoundSerial, Is.EqualTo(1), "完成态再次播放仍是同一轮，序号不变。");
            Assert.That(replay.After.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void NaturalCompletion_ThenReplayAndCompleteAgain_StopRestoresOriginalRoundBaseline()
        {
            var model = PlayingModel();
            model.NotifyPlaybackCompleted(1);
            var replay = model.Play();
            Assert.That(replay.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            model.NotifyPlaybackCompleted(1);

            var stop = model.Stop();

            Assert.That(stop.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                stop,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(stop.After.IsRoundOpen, Is.False);
            Assert.That(stop.After.HasBaseline, Is.False);
            Assert.That(stop.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(stop.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(stop.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void Scrub_AfterNaturalCompletion_KeepsSameRoundAndBaseline()
        {
            var model = PlayingModel();
            model.NotifyPlaybackCompleted(1);

            var scrub = model.Scrub();

            Assert.That(scrub.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(scrub, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(scrub);
            Assert.That(scrub.After.IsRoundOpen, Is.True);
            Assert.That(scrub.After.HasBaseline, Is.True);
            Assert.That(scrub.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(scrub.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void Stop_AfterNaturalCompletion_RestoresOriginalBaseline()
        {
            var model = PlayingModel();
            model.NotifyPlaybackCompleted(1);

            var stop = model.Stop();

            Assert.That(stop.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                stop,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(stop.After.IsRoundOpen, Is.False);
            Assert.That(stop.After.HasBaseline, Is.False);
            Assert.That(stop.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(stop.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(stop.After.ActToken, Is.EqualTo(ActA));
        }

        [Test]
        public void NotifyPlaybackFailed_WhilePlaying_KeepsRoundOpenAndBaseline()
        {
            var model = PlayingModel();

            var failed = model.NotifyPlaybackFailed(1);

            Assert.That(failed.Action, Is.EqualTo(ActPreviewRoundAction.PlaybackFailed));
            Assert.That(failed.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(failed, ActPreviewRoundCommand.KeepRound);
            AssertNoCaptureOrRestore(failed);
            Assert.That(failed.After.IsRoundOpen, Is.True, "求值失败不能让原基线被遗忘。");
            Assert.That(failed.After.HasBaseline, Is.True);
            Assert.That(failed.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Failed));
            Assert.That(failed.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void Stop_AfterPlaybackFailed_StillRestoresBaseline()
        {
            var model = PlayingModel();
            model.NotifyPlaybackFailed(1);

            var stop = model.Stop();

            Assert.That(stop.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                stop,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(stop.After.IsRoundOpen, Is.False);
            Assert.That(stop.After.HasBaseline, Is.False);
            Assert.That(stop.After.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void NotifyPlaybackFailed_FromStaleRoundAfterNewRoundStarted_IsIgnored()
        {
            var model = PlayingModel();
            model.Stop();
            model.Play();

            var stale = model.NotifyPlaybackFailed(1);

            AssertUnchangedNoSideEffects(stale, model);
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(model.RoundSerial, Is.EqualTo(2));
        }

        // =====================================================================
        // 四、停止、重复停止与下一轮新基线
        // =====================================================================

        [Test]
        public void Stop_WhilePlaying_EndsRoundRestoresBaselineZeroesTimeAndKeepsTarget()
        {
            var model = PlayingModel();

            var stop = model.Stop();

            Assert.That(stop.Action, Is.EqualTo(ActPreviewRoundAction.Stop));
            Assert.That(stop.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                stop,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(stop.Commands[0], Is.EqualTo(ActPreviewRoundCommand.EndRound), "先结束本轮会话。");
            Assert.That(stop.Commands[1], Is.EqualTo(ActPreviewRoundCommand.CleanupTemporaryFacilities), "再撤销接管/移除临时设施。");
            Assert.That(stop.Commands[2], Is.EqualTo(ActPreviewRoundCommand.RestoreBaseline), "然后按基线还原目标根。");
            Assert.That(stop.Commands[3], Is.EqualTo(ActPreviewRoundCommand.ResetTimeToZero), "时间归 0。");
            Assert.That(stop.Commands[4], Is.EqualTo(ActPreviewRoundCommand.KeepTarget), "保留目标选择。");
            Assert.That(stop.After.IsRoundOpen, Is.False);
            Assert.That(stop.After.HasBaseline, Is.False);
            Assert.That(stop.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(stop.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(stop.After.ActToken, Is.EqualTo(ActA));
            Assert.That(stop.After.IsDedicatedSceneActive, Is.True);
            Assert.That(stop.After.RoundSerial, Is.EqualTo(1), "结束本轮后保留最后序号；下一次新一轮才递增。");
            Assert.That(model.State, Is.EqualTo(stop.After));
        }

        [Test]
        public void Stop_WhilePaused_RestoresBaseline()
        {
            var model = PlayingModel();
            model.Pause();

            var stop = model.Stop();

            Assert.That(stop.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                stop,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(stop.After.IsRoundOpen, Is.False);
            Assert.That(stop.After.HasBaseline, Is.False);
            Assert.That(stop.After.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void Stop_ThenPlay_StartsNewRoundWithFreshBaselineAndNewSerial()
        {
            var model = PlayingModel();
            var stop = model.Stop();
            Assert.That(stop.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            Assert.That(model.IsRoundOpen, Is.False);

            var nextPlay = model.Play();

            Assert.That(nextPlay.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(nextPlay, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(nextPlay.Before.IsRoundOpen, Is.False, "停止后处于空闲态，下一次有效动作重新取基线。");
            Assert.That(nextPlay.Before.HasBaseline, Is.False);
            Assert.That(nextPlay.After.IsRoundOpen, Is.True);
            Assert.That(nextPlay.After.HasBaseline, Is.True);
            Assert.That(nextPlay.After.RoundSerial, Is.EqualTo(2), "新一轮序号必须递增，不复用旧轮基线。");
            Assert.That(nextPlay.After.TargetToken, Is.EqualTo(TargetA), "停止保留了目标，下一轮仍用同一目标。");
            Assert.That(nextPlay.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
        }

        [Test]
        public void Stop_ThenScrub_StartsNewRoundWithFreshBaselineAndNewSerial()
        {
            var model = PlayingModel();
            model.Stop();

            var nextScrub = model.Scrub();

            Assert.That(nextScrub.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(nextScrub, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(nextScrub.Before.HasBaseline, Is.False);
            Assert.That(nextScrub.After.IsRoundOpen, Is.True);
            Assert.That(nextScrub.After.HasBaseline, Is.True);
            Assert.That(nextScrub.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(nextScrub.After.RoundSerial, Is.EqualTo(2));
            Assert.That(nextScrub.After.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void Stop_Repeatedly_IsIdempotentWithoutDuplicateRestore()
        {
            var model = PlayingModel();
            var first = model.Stop();
            Assert.That(first.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            var stateAfterFirstStop = model.State;

            var second = model.Stop();

            AssertUnchangedNoSideEffects(second, model);
            Assert.That(second.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "重复停止不得再次还原。");
            Assert.That(model.State, Is.EqualTo(stateAfterFirstStop));
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void Stop_WithoutOpenRound_IsUnchangedNoOp()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var stop = model.Stop();

            AssertUnchangedNoSideEffects(stop, model);
            Assert.That(stop.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.False);
        }

        [Test]
        public void Stop_OnFreshModel_IsUnchangedNoOp()
        {
            var model = NewModel();

            var stop = model.Stop();

            AssertUnchangedNoSideEffects(stop, model);
            Assert.That(stop.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.TargetToken, Is.Null);
        }

        [Test]
        public void Play_WhileAlreadyPlaying_IsUnchangedNoOp()
        {
            var model = PlayingModel();

            var duplicate = model.Play();

            AssertUnchangedNoSideEffects(duplicate, model);
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(model.RoundSerial, Is.EqualTo(1));
        }

        // =====================================================================
        // 五、换目标、清目标与无效目标赋值
        // =====================================================================

        [Test]
        public void SelectTarget_AnotherValidTarget_WhileRoundOpen_EndsAndRestoresOldTargetBeforeSelectingNewTarget()
        {
            var model = PlayingModel(TargetA);

            var decision = model.SelectTarget(TargetB);

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.SelectTarget));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero);
            Assert.That(decision.Commands[2], Is.EqualTo(ActPreviewRoundCommand.RestoreBaseline), "还原命令只针对旧目标。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False, "换目标不得为新目标取基线。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.StartRound), Is.False, "换目标不得为新目标开轮。");
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetB), "旧目标还原/归零后才切到新目标。");
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False, "新目标没有基线。");
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1), "旧轮序号保留，但不属于新目标。");
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
        }

        [Test]
        public void NewTarget_AfterSwitch_IsNotRestoredAndNeedsItsOwnFirstValidActionForBaseline()
        {
            var model = PlayingModel(TargetA);
            model.SelectTarget(TargetB);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);

            var stop = model.Stop();

            AssertUnchangedNoSideEffects(stop, model);
            Assert.That(stop.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "新目标没有基线，停止不得还原新目标。");
            Assert.That(model.TargetToken, Is.EqualTo(TargetB));

            var play = model.Play();

            Assert.That(play.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(play, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(play.Before.TargetToken, Is.EqualTo(TargetB));
            Assert.That(play.Before.HasBaseline, Is.False, "新目标在首个有效动作前没有基线。");
            Assert.That(play.After.TargetToken, Is.EqualTo(TargetB));
            Assert.That(play.After.IsRoundOpen, Is.True);
            Assert.That(play.After.HasBaseline, Is.True);
            Assert.That(play.After.RoundSerial, Is.EqualTo(2), "新目标的新轮必须使用新序号。");
        }

        [Test]
        public void SelectTarget_AnotherTarget_WhileIdleWithTarget_ResetsTimeWithoutRestoreOrCapture()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.SelectTarget(TargetB);

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.ResetTimeToZero);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "空闲没有基线，不得还原。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetB));
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void SelectTarget_SameTarget_WhileRoundOpen_IsIdempotentNoOp()
        {
            var model = PlayingModel(TargetA);

            var decision = model.SelectTarget(TargetA);

            AssertUnchangedNoSideEffects(decision, model);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.EndRound), Is.False);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(model.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void SelectTarget_SameTarget_WhileIdle_IsIdempotentNoOp()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.SelectTarget(TargetA);

            AssertUnchangedNoSideEffects(decision, model);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
        }

        [Test]
        public void SelectTarget_AfterNaturalCompletion_EndsAndRestoresBaselineBeforeSwitch()
        {
            var model = PlayingModel(TargetA);
            model.NotifyPlaybackCompleted(1);

            var decision = model.SelectTarget(TargetB);

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero);
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetB));
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.IsCompletedRound, Is.False);
        }

        [Test]
        public void ClearTarget_WhileRoundOpen_EndsAndRestoresOldTargetZeroesTimeAndClearsTarget()
        {
            var model = PlayingModel(TargetA);

            var decision = model.ClearTarget();

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.ClearTarget));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA), "清目标保留当前 Act。");
            Assert.That(decision.After.IsDedicatedSceneActive, Is.True);
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void ClearTarget_WhileIdleWithTarget_ClearsTargetAndZeroesTimeWithoutRestore()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.ClearTarget();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.ResetTimeToZero, ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "空闲没有基线，不得还原。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
        }

        [Test]
        public void ClearTarget_WhenNoTarget_IsIdempotentNoOp()
        {
            var model = NewModel();

            var decision = model.ClearTarget();

            AssertUnchangedNoSideEffects(decision, model);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.TargetToken, Is.Null);
            Assert.That(model.IsRoundOpen, Is.False);
        }

        [Test]
        public void ClearTarget_Repeatedly_IsIdempotentWithoutDuplicateRestore()
        {
            var model = PlayingModel(TargetA);
            var first = model.ClearTarget();
            Assert.That(first.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));

            var second = model.ClearTarget();

            AssertUnchangedNoSideEffects(second, model);
            Assert.That(second.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "重复清目标不得再还原。");
            Assert.That(model.TargetToken, Is.Null);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
        }

        [Test]
        public void ClearTarget_AfterNaturalCompletion_RestoresBaselineAndClearsTarget()
        {
            var model = PlayingModel(TargetA);
            model.NotifyPlaybackCompleted(1);

            var decision = model.ClearTarget();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
        }

        [Test]
        public void RejectTargetAssignment_WhileRoundOpen_DoesNotEndOrAlterCurrentEffectiveRound()
        {
            var model = PlayingModel(TargetA);
            model.Pause();

            var decision = model.RejectTargetAssignment("目标不在当前专用场景中");

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.RejectTargetAssignment));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Rejected));
            Assert.That(decision.IsRejected, Is.True);
            AssertNoCommands(decision);
            Assert.That(decision.Reason, Is.EqualTo("目标不在当前专用场景中"));
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.EndRound), Is.False, "无效目标赋值不得结束本轮。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "无效目标赋值不得还原当前有效目标。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(decision.After, Is.EqualTo(decision.Before));
            Assert.That(model.TargetToken, Is.EqualTo(TargetA), "既有有效目标必须保留。");
            Assert.That(model.IsRoundOpen, Is.True, "当前有效轮必须保留。");
            Assert.That(model.HasBaseline, Is.True, "当前有效轮的原基线必须保留。");
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(model.RoundSerial, Is.EqualTo(1));

            var resume = model.Resume();
            Assert.That(resume.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(resume, ActPreviewRoundCommand.KeepRound);
            var stop = model.Stop();
            Assert.That(stop.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                stop,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
        }

        [Test]
        public void RejectTargetAssignment_WhilePlaying_LeavesPhaseAndRoundUntouched()
        {
            var model = PlayingModel(TargetA);

            var decision = model.RejectTargetAssignment("目标来自其他场景");

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Rejected));
            AssertNoCommands(decision);
            Assert.That(decision.After, Is.EqualTo(decision.Before));
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(model.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void RejectTargetAssignment_WhileIdle_KeepsExistingTargetWithoutStartingRound()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.RejectTargetAssignment("目标来自其他场景");

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Rejected));
            AssertNoCommands(decision);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.RoundSerial, Is.EqualTo(0));
        }

        // =====================================================================
        // 六、切换当前 Act
        // =====================================================================

        [Test]
        public void ChangeAct_WhileRoundOpen_EndsAndRestoresOldRoundZeroesTimeAndKeepsValidTarget()
        {
            var model = PlayingModel(TargetA);

            var decision = model.ChangeAct(ActB);

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.ChangeAct));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False, "切 Act 不得为新 Act 提前取基线。");
            Assert.That(decision.After.ActToken, Is.EqualTo(ActB));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA), "目标仍有效时保留目标。");
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void ChangeAct_ThenPlay_StartsNewRoundUnderNewActWithFreshBaseline()
        {
            var model = PlayingModel(TargetA);
            model.ChangeAct(ActB);

            var play = model.Play();

            Assert.That(play.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(play, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(play.Before.ActToken, Is.EqualTo(ActB));
            Assert.That(play.Before.TargetToken, Is.EqualTo(TargetA));
            Assert.That(play.Before.HasBaseline, Is.False, "换 Act 后、新轮首次动作前没有基线。");
            Assert.That(play.After.ActToken, Is.EqualTo(ActB));
            Assert.That(play.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(play.After.IsRoundOpen, Is.True);
            Assert.That(play.After.HasBaseline, Is.True);
            Assert.That(play.After.RoundSerial, Is.EqualTo(2));
        }

        [Test]
        public void ChangeAct_WhileRoundOpen_TargetNoLongerValid_RestoresOldTargetThenClearsTarget()
        {
            var model = PlayingModel(TargetA);

            var decision = model.ChangeAct(ActB, false);

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.After.ActToken, Is.EqualTo(ActB));
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);

            var play = model.Play();
            AssertRejectedNoSideEffects(play, model);
            Assert.That(model.IsRoundOpen, Is.False);
        }

        [Test]
        public void ChangeAct_WhileIdleWithTarget_KeepsTargetZeroesTimeWithoutRestoreOrCapture()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.ChangeAct(ActB);

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.ResetTimeToZero, ActPreviewRoundCommand.KeepTarget);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "空闲没有基线，不得还原。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(decision.After.ActToken, Is.EqualTo(ActB));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
        }

        [Test]
        public void ChangeAct_ToSameAct_WhileRoundOpen_IsIdempotentNoOp()
        {
            var model = PlayingModel(TargetA);

            var decision = model.ChangeAct(ActA);

            AssertUnchangedNoSideEffects(decision, model);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.EndRound), Is.False);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.ActToken, Is.EqualTo(ActA));
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(model.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void ChangeAct_WhenNoTargetNoRound_OnlyZeroesTimeAndSwitches()
        {
            var model = NewModel();

            var decision = model.ChangeAct(ActB);

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.ResetTimeToZero);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.KeepTarget), Is.False);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.ClearTarget), Is.False);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(decision.After.ActToken, Is.EqualTo(ActB));
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void ChangeAct_ToNull_EndsRoundKeepsValidTargetButRejectsNextPreview()
        {
            var model = PlayingModel(TargetA);

            var decision = model.ChangeAct(null);

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(decision.After.ActToken, Is.Null);
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);

            var play = model.Play();
            AssertRejectedNoSideEffects(play, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);

            var scrub = model.Scrub();
            AssertRejectedNoSideEffects(scrub, model);
            Assert.That(model.IsRoundOpen, Is.False);
        }

        [Test]
        public void ChangeAct_AfterNaturalCompletion_RestoresBaselineAndSwitches()
        {
            var model = PlayingModel(TargetA);
            model.NotifyPlaybackCompleted(1);

            var decision = model.ChangeAct(ActB);

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(decision.After.ActToken, Is.EqualTo(ActB));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(decision.After.IsRoundOpen, Is.False);
        }

        // =====================================================================
        // 七、切走/关闭专用场景、切回与迟到通知
        // =====================================================================

        [Test]
        public void LeaveDedicatedScene_WhileRoundOpen_EndsAndRestoresZeroesTimeClearsTargetAndKeepsAct()
        {
            var model = PlayingModel(TargetA);

            var decision = model.LeaveDedicatedScene();

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.LeaveDedicatedScene));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.After.IsDedicatedSceneActive, Is.False);
            Assert.That(decision.After.TargetToken, Is.Null, "切走专用场景必须清空目标。");
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA), "切走专用场景保留当前 Act。");
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void LeaveDedicatedScene_WhileIdleWithTarget_ZeroesTimeAndClearsTargetWithoutRestore()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.LeaveDedicatedScene();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.ResetTimeToZero, ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "空闲没有基线，不得还原。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(decision.After.IsDedicatedSceneActive, Is.False);
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
            Assert.That(decision.After.IsRoundOpen, Is.False);
        }

        [Test]
        public void LeaveDedicatedScene_WhenAlreadyInactive_IsIdempotentNoOp()
        {
            var model = PlayingModel(TargetA);
            model.LeaveDedicatedScene();

            var second = model.LeaveDedicatedScene();

            AssertUnchangedNoSideEffects(second, model);
            Assert.That(second.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(second.HasCommand(ActPreviewRoundCommand.ClearTarget), Is.False);
            Assert.That(model.IsDedicatedSceneActive, Is.False);
            Assert.That(model.TargetToken, Is.Null);
            Assert.That(model.IsRoundOpen, Is.False);
        }

        [Test]
        public void CloseDedicatedScene_WhileRoundOpen_BehavesLikeLeaveAndKeepsAct()
        {
            var model = PlayingModel(TargetA);

            var decision = model.CloseDedicatedScene();

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.CloseDedicatedScene));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.After.IsDedicatedSceneActive, Is.False);
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
        }

        [Test]
        public void EnterDedicatedScene_AfterLeaving_DoesNotAutoStartOrRestoreOldTarget()
        {
            var model = PlayingModel(TargetA);
            model.LeaveDedicatedScene();

            var enter = model.EnterDedicatedScene();

            Assert.That(enter.Action, Is.EqualTo(ActPreviewRoundAction.EnterDedicatedScene));
            Assert.That(enter.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertNoCommands(enter);
            Assert.That(enter.After.IsDedicatedSceneActive, Is.True);
            Assert.That(enter.After.TargetToken, Is.Null, "切回不自动选回旧目标。");
            Assert.That(enter.After.IsRoundOpen, Is.False, "切回不自动开始新轮。");
            Assert.That(enter.After.HasBaseline, Is.False);
            Assert.That(enter.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(enter.After.ActToken, Is.EqualTo(ActA), "切回保留当前 Act。");
            Assert.That(enter.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(enter.HasCommand(ActPreviewRoundCommand.StartRound), Is.False);
            Assert.That(enter.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);

            var play = model.Play();
            AssertRejectedNoSideEffects(play, model);
            Assert.That(model.IsRoundOpen, Is.False, "切回后无目标时播放不得开始轮或对旧目标求值。");
            Assert.That(model.HasBaseline, Is.False);

            var selectNew = model.SelectTarget(TargetB);
            Assert.That(selectNew.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertNoCommands(selectNew);
            Assert.That(model.IsRoundOpen, Is.False);

            var playNew = model.Play();
            Assert.That(playNew.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(playNew, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(playNew.After.TargetToken, Is.EqualTo(TargetB));
            Assert.That(playNew.After.RoundSerial, Is.EqualTo(2), "新目标的新轮使用新序号，不复用旧基线。");
            Assert.That(playNew.After.IsRoundOpen, Is.True);
            Assert.That(playNew.After.HasBaseline, Is.True);
        }

        [Test]
        public void EnterDedicatedScene_WhenAlreadyActive_IsIdempotentNoOp()
        {
            var model = PlayingModel(TargetA);

            var enter = model.EnterDedicatedScene();

            AssertUnchangedNoSideEffects(enter, model);
            Assert.That(model.IsDedicatedSceneActive, Is.True);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.True, "重复进入通知不得打断当前轮。");
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
        }

        [Test]
        public void LeaveDedicatedScene_AfterNaturalCompletion_RestoresBaselineAndClearsTarget()
        {
            var model = PlayingModel(TargetA);
            model.NotifyPlaybackCompleted(1);

            var leave = model.LeaveDedicatedScene();

            Assert.That(leave.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                leave,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(leave.After.IsDedicatedSceneActive, Is.False);
            Assert.That(leave.After.TargetToken, Is.Null);
            Assert.That(leave.After.IsRoundOpen, Is.False);
            Assert.That(leave.After.HasBaseline, Is.False);
            Assert.That(leave.After.ActToken, Is.EqualTo(ActA));
        }

        [Test]
        public void NotifyPlaybackCompleted_AfterLeavingScene_IsIgnoredAndCannotCloseNewRound()
        {
            var model = PlayingModel(TargetA);
            model.LeaveDedicatedScene();

            var late = model.NotifyPlaybackCompleted(1);

            AssertUnchangedNoSideEffects(late, model);
            Assert.That(late.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);

            model.EnterDedicatedScene();
            model.SelectTarget(TargetB);
            var playNew = model.Play();
            Assert.That(playNew.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            Assert.That(model.RoundSerial, Is.EqualTo(2));

            var staleAgain = model.NotifyPlaybackCompleted(1);

            AssertUnchangedNoSideEffects(staleAgain, model);
            Assert.That(staleAgain.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(model.RoundSerial, Is.EqualTo(2));
        }

        [Test]
        public void NotifyLoopWrapped_AfterStop_IsIgnored()
        {
            var model = PlayingModel(TargetA);
            model.Stop();

            var late = model.NotifyLoopWrapped(1);

            AssertUnchangedNoSideEffects(late, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
        }

        // =====================================================================
        // 八、关窗、脚本重载、窗口清理与修改场景路径
        // =====================================================================

        [Test]
        public void CloseWindow_WhileRoundOpen_RestoresBaselineCleansUpZeroesTimeAndClearsTarget()
        {
            var model = PlayingModel(TargetA);

            var decision = model.CloseWindow();

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.CloseWindow));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(decision.After.TargetToken, Is.Null, "关窗后窗口级目标选择不残留。");
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void CloseWindow_WhileIdleWithTarget_CleansUpZeroesTimeAndClearsTargetWithoutRestore()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.CloseWindow();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "空闲没有基线，不得还原。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
        }

        [Test]
        public void CloseWindow_Repeatedly_IsIdempotentNoOp()
        {
            var model = PlayingModel(TargetA);
            model.CloseWindow();

            var second = model.CloseWindow();

            AssertUnchangedNoSideEffects(second, model);
            Assert.That(second.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(second.HasCommand(ActPreviewRoundCommand.CleanupTemporaryFacilities), Is.False);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.TargetToken, Is.Null);
        }

        [Test]
        public void ReloadScripts_WhileRoundOpen_RestoresBaselineCleansUpZeroesTimeAndClearsTarget()
        {
            var model = PlayingModel(TargetA);

            var decision = model.ReloadScripts();

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.ReloadScripts));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
        }

        [Test]
        public void ReloadScripts_WhenIdleClean_IsUnchangedNoOp()
        {
            var model = NewModel();

            var decision = model.ReloadScripts();

            AssertUnchangedNoSideEffects(decision, model);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CleanupTemporaryFacilities), Is.False);
            Assert.That(model.IsRoundOpen, Is.False);
        }

        [Test]
        public void CleanupWindow_WhileRoundOpen_RestoresBaselineAndCleansUp()
        {
            var model = PlayingModel(TargetA);

            var decision = model.CleanupWindow();

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.CleanupWindow));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.TargetToken, Is.Null);
        }

        [Test]
        public void ChangeScenePath_WhileRoundOpen_EndsAndRestoresOldRoundZeroesTimeClearsTargetAndKeepsAct()
        {
            var model = PlayingModel(TargetA);

            var decision = model.ChangeScenePath();

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.ChangeScenePath));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.After.IsDedicatedSceneActive, Is.False, "旧场景不再被认作专用场景。");
            Assert.That(decision.After.TargetToken, Is.Null, "旧目标失效。");
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA), "改路径保留当前 Act。");
        }

        [Test]
        public void ChangeScenePath_ThenEnteringNewScene_DoesNotAutoStartOrReuseOldTarget()
        {
            var model = PlayingModel(TargetA);
            model.ChangeScenePath();

            var enter = model.EnterDedicatedScene();
            Assert.That(enter.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertNoCommands(enter);
            Assert.That(model.TargetToken, Is.Null);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.ActToken, Is.EqualTo(ActA));

            var play = model.Play();
            AssertRejectedNoSideEffects(play, model);
            Assert.That(model.IsRoundOpen, Is.False);

            model.SelectTarget(TargetB);
            var playNew = model.Play();
            Assert.That(playNew.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(playNew, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(playNew.After.TargetToken, Is.EqualTo(TargetB));
            Assert.That(playNew.After.RoundSerial, Is.EqualTo(2));
            Assert.That(playNew.After.IsRoundOpen, Is.True);
            Assert.That(playNew.After.HasBaseline, Is.True);
        }

        [Test]
        public void ChangeScenePath_WhileIdleWithTarget_ClearsTargetWithoutRestore()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.ChangeScenePath();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.ResetTimeToZero, ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "空闲没有基线，不得还原。");
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(decision.After.IsDedicatedSceneActive, Is.False);
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
            Assert.That(decision.After.IsRoundOpen, Is.False);
        }

        [Test]
        public void ChangeScenePath_WhenAlreadyInactiveAndClean_IsIdempotentNoOp()
        {
            var model = NewModel(ActA, false);

            var decision = model.ChangeScenePath();

            AssertUnchangedNoSideEffects(decision, model);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.IsDedicatedSceneActive, Is.False);
            Assert.That(model.TargetToken, Is.Null);
            Assert.That(model.IsRoundOpen, Is.False);
        }

        [Test]
        public void ChangeScenePath_WhileRoundOpenInPlay_EndsAndCleansUpWithoutRestoringPlayBaseline()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            var playInPlay = model.Play();
            Assert.That(playInPlay.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            Assert.That(model.RoundSerial, Is.EqualTo(2));

            var decision = model.ChangeScenePath();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "Play 域离场由引擎退出 Play 时恢复场景，模型不套快照还原。");
            Assert.That(decision.After.IsDedicatedSceneActive, Is.False);
            Assert.That(decision.After.TargetToken, Is.Null);
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
        }

        // =====================================================================
        // 九、Play 往返
        // =====================================================================

        [Test]
        public void EnterPlay_WhileEditModeRoundOpen_EndsAndRestoresEditModeRoundZeroesTimeAndKeepsTarget()
        {
            var model = PlayingModel(TargetA);

            var decision = model.EnterPlay();

            Assert.That(decision.Action, Is.EqualTo(ActPreviewRoundAction.EnterPlay));
            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                decision,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False, "进入 Play 不取 Play 域新基线。");
            Assert.That(decision.After.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(decision.After.IsRoundOpen, Is.False, "进入 Play 不自动开始新轮。");
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA), "有效目标选择保留到 Play 域核对。");
            Assert.That(decision.After.ActToken, Is.EqualTo(ActA));
            Assert.That(decision.After.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void EnterPlay_ThenReloadedTargetIsNoLongerSameObject_ClearTargetOnlyClearsWithoutRestore()
        {
            var model = PlayingModel(TargetA);
            var enter = model.EnterPlay();
            Assert.That(enter.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                enter,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(model.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(model.IsRoundOpen, Is.False);

            // 进入 Play 域后核对对象身份失败：Play 域的新目标没有基线，只清目标、不还原新目标。
            var mismatch = model.ClearTarget();

            Assert.That(mismatch.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(mismatch, ActPreviewRoundCommand.ResetTimeToZero, ActPreviewRoundCommand.ClearTarget);
            Assert.That(mismatch.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "Play 域的新目标没有基线，不得还原新目标。");
            Assert.That(mismatch.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(mismatch.After.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(mismatch.After.TargetToken, Is.Null);
            Assert.That(mismatch.After.IsRoundOpen, Is.False);
            Assert.That(mismatch.After.HasBaseline, Is.False);
            Assert.That(mismatch.After.ActToken, Is.EqualTo(ActA));
        }

        [Test]
        public void EnterPlay_WhileEditModeIdleWithTarget_KeepsTargetWithoutBaselineOrRestore()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);

            var decision = model.EnterPlay();

            Assert.That(decision.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(decision, ActPreviewRoundCommand.KeepTarget);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(decision.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(decision.After.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(decision.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(decision.After.IsRoundOpen, Is.False);
            Assert.That(decision.After.HasBaseline, Is.False);
            Assert.That(decision.After.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void EnterPlay_WhenAlreadyInPlay_IsIdempotentNoOpAndDoesNotEndPlayRound()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            var playInPlay = model.Play();
            Assert.That(playInPlay.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            Assert.That(model.RoundSerial, Is.EqualTo(2));

            var duplicateEnter = model.EnterPlay();

            AssertUnchangedNoSideEffects(duplicateEnter, model);
            Assert.That(duplicateEnter.HasCommand(ActPreviewRoundCommand.EndRound), Is.False);
            Assert.That(duplicateEnter.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(model.IsRoundOpen, Is.True, "重复进入 Play 通知不得结束 Play 域内已开始的本轮。");
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.RoundSerial, Is.EqualTo(2));
        }

        [Test]
        public void Play_InPlayDomain_StartsPlayRoundWithFreshBaseline()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            Assert.That(model.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));

            var play = model.Play();

            Assert.That(play.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(play, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(play.After.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(play.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(play.After.IsRoundOpen, Is.True);
            Assert.That(play.After.HasBaseline, Is.True);
            Assert.That(play.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(play.After.RoundSerial, Is.EqualTo(2), "Play 域的新轮使用新序号，不复用 EditMode 轮基线。");
        }

        [Test]
        public void Stop_InPlayDomain_RestoresBaselineZeroesTimeCleansUpAndKeepsTarget()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            model.Play();

            var stop = model.Stop();

            Assert.That(stop.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                stop,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(stop.After.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(stop.After.IsRoundOpen, Is.False);
            Assert.That(stop.After.HasBaseline, Is.False);
            Assert.That(stop.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(stop.After.RoundSerial, Is.EqualTo(2));
        }

        [Test]
        public void ExitPlay_WhilePlayRoundOpen_OnlyCleansUpZeroesTimeAndKeepsValidTarget_WithoutRestoringBaseline()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            var playInPlay = model.Play();
            Assert.That(playInPlay.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            Assert.That(model.RoundSerial, Is.EqualTo(2));
            Assert.That(model.IsRoundOpen, Is.True);

            var exit = model.ExitPlay(true);

            Assert.That(exit.Action, Is.EqualTo(ActPreviewRoundAction.ExitPlay));
            Assert.That(exit.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                exit,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(exit.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "退出 Play 只清理不还原；由引擎退出 Play 自行恢复场景。");
            Assert.That(exit.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(exit.After.Domain, Is.EqualTo(ActPreviewDomain.EditMode));
            Assert.That(exit.After.IsRoundOpen, Is.False, "退出 Play 不自动开始新轮。");
            Assert.That(exit.After.HasBaseline, Is.False);
            Assert.That(exit.After.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(exit.After.TargetToken, Is.EqualTo(TargetA), "目标仍是专用场景中同一对象则保留。");
            Assert.That(exit.After.ActToken, Is.EqualTo(ActA));
            Assert.That(exit.After.RoundSerial, Is.EqualTo(2));
        }

        [Test]
        public void ExitPlay_WhilePlayRoundOpen_TargetGone_ClearsTargetWithoutRestoringBaseline()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            model.Play();

            var exit = model.ExitPlay(false);

            Assert.That(exit.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                exit,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(exit.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(exit.After.Domain, Is.EqualTo(ActPreviewDomain.EditMode));
            Assert.That(exit.After.TargetToken, Is.Null, "跨 Play 已不是同一对象/不存在时不得保留悬空引用。");
            Assert.That(exit.After.IsRoundOpen, Is.False);
            Assert.That(exit.After.HasBaseline, Is.False);

            var play = model.Play();
            AssertRejectedNoSideEffects(play, model);
            Assert.That(model.IsRoundOpen, Is.False);
        }

        [Test]
        public void ExitPlay_WhenPlayRoundNeverStarted_CleansUpZeroesTimeAndKeepsValidTarget()
        {
            var model = NewModel();
            model.SelectTarget(TargetA);
            model.EnterPlay();
            Assert.That(model.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.RoundSerial, Is.EqualTo(0));

            var exit = model.ExitPlay(true);

            Assert.That(exit.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                exit,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(exit.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(exit.HasCommand(ActPreviewRoundCommand.EndRound), Is.False, "从未开始轮时无需结束轮。");
            Assert.That(exit.After.Domain, Is.EqualTo(ActPreviewDomain.EditMode));
            Assert.That(exit.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(exit.After.IsRoundOpen, Is.False);
            Assert.That(exit.After.HasBaseline, Is.False);
            Assert.That(exit.After.RoundSerial, Is.EqualTo(0));
        }

        [Test]
        public void ExitPlay_WhenNeverInPlay_IsIdempotentNoOpAndDoesNotEndEditModeRound()
        {
            var model = PlayingModel(TargetA);

            var exit = model.ExitPlay();

            AssertUnchangedNoSideEffects(exit, model);
            Assert.That(exit.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "迟到的退出通知不得还原 EditMode 轮。");
            Assert.That(exit.HasCommand(ActPreviewRoundCommand.EndRound), Is.False);
            Assert.That(model.Domain, Is.EqualTo(ActPreviewDomain.EditMode));
            Assert.That(model.IsRoundOpen, Is.True, "EditMode 轮必须保持未结束。");
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void ExitPlay_Repeatedly_IsIdempotentNoOp()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            model.Play();
            var firstExit = model.ExitPlay(true);
            Assert.That(firstExit.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            var stateAfterExit = model.State;

            var secondExit = model.ExitPlay(true);

            AssertUnchangedNoSideEffects(secondExit, model);
            Assert.That(secondExit.HasCommand(ActPreviewRoundCommand.CleanupTemporaryFacilities), Is.False);
            Assert.That(secondExit.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(model.State, Is.EqualTo(stateAfterExit));
            Assert.That(model.Domain, Is.EqualTo(ActPreviewDomain.EditMode));
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
        }

        [Test]
        public void ExitPlay_ThenLatePlaybackNotificationsFromOldPlayRound_AreIgnored()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            model.Play();
            Assert.That(model.RoundSerial, Is.EqualTo(2));
            var exit = model.ExitPlay(true);
            Assert.That(exit.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));

            var lateCompletion = model.NotifyPlaybackCompleted(2);
            var lateLoopWrap = model.NotifyLoopWrapped(2);
            var lateFailure = model.NotifyPlaybackFailed(2);

            AssertUnchangedNoSideEffects(lateCompletion, model);
            AssertUnchangedNoSideEffects(lateLoopWrap, model);
            AssertUnchangedNoSideEffects(lateFailure, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.Domain, Is.EqualTo(ActPreviewDomain.EditMode));

            var playAfterExit = model.Play();
            Assert.That(playAfterExit.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(playAfterExit, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(model.RoundSerial, Is.EqualTo(3), "退出 Play 后尚未自动开始；再次点播放才开启 EditMode 新轮。");

            var staleCompletion = model.NotifyPlaybackCompleted(2);
            AssertUnchangedNoSideEffects(staleCompletion, model);
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(model.RoundSerial, Is.EqualTo(3));
        }

        [Test]
        public void ExitPlay_ThenPlayInEditMode_StartsNewRoundWithFreshBaseline()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            model.Play();
            var exit = model.ExitPlay(true);
            Assert.That(exit.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            Assert.That(exit.After.IsRoundOpen, Is.False, "退出 Play 后必须先处于空闲，不自动开始新轮。");
            Assert.That(exit.After.TargetToken, Is.EqualTo(TargetA));

            var play = model.Play();

            Assert.That(play.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(play, ActPreviewRoundCommand.CaptureBaseline, ActPreviewRoundCommand.StartRound);
            Assert.That(play.Before.IsRoundOpen, Is.False);
            Assert.That(play.Before.HasBaseline, Is.False);
            Assert.That(play.Before.Domain, Is.EqualTo(ActPreviewDomain.EditMode));
            Assert.That(play.After.IsRoundOpen, Is.True);
            Assert.That(play.After.HasBaseline, Is.True);
            Assert.That(play.After.TargetToken, Is.EqualTo(TargetA));
            Assert.That(play.After.RoundSerial, Is.EqualTo(3));
        }

        [Test]
        public void LeaveDedicatedScene_DuringPlay_EndsAndCleansUpWithoutRestoringPlayBaseline()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            model.Play();
            Assert.That(model.RoundSerial, Is.EqualTo(2));

            var leave = model.LeaveDedicatedScene();

            Assert.That(leave.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                leave,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(leave.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "Play 域离场只清理不还原。");
            Assert.That(leave.After.Domain, Is.EqualTo(ActPreviewDomain.Play));
            Assert.That(leave.After.IsDedicatedSceneActive, Is.False);
            Assert.That(leave.After.TargetToken, Is.Null);
            Assert.That(leave.After.IsRoundOpen, Is.False);
            Assert.That(leave.After.HasBaseline, Is.False);
            Assert.That(leave.After.ActToken, Is.EqualTo(ActA));
        }

        [Test]
        public void CloseWindow_DuringPlay_CleansUpWithoutRestoringPlayBaseline()
        {
            var model = PlayingModel(TargetA);
            model.EnterPlay();
            model.Play();
            Assert.That(model.RoundSerial, Is.EqualTo(2));

            var close = model.CloseWindow();

            Assert.That(close.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                close,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.ClearTarget);
            Assert.That(close.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False, "Play 域关窗只清理不还原。");
            Assert.That(close.After.IsRoundOpen, Is.False);
            Assert.That(close.After.HasBaseline, Is.False);
            Assert.That(close.After.TargetToken, Is.Null);
            Assert.That(close.After.ActToken, Is.EqualTo(ActA));
            Assert.That(close.After.Domain, Is.EqualTo(ActPreviewDomain.Play));
        }

        // =====================================================================
        // 十、被拒绝动作不破坏当前有效轮
        // =====================================================================

        [Test]
        public void Play_BlockedWhilePaused_DoesNotEndOrAlterCurrentRound()
        {
            var model = PlayingModel(TargetA);
            model.Pause();

            var blocked = model.Play(ActPreviewActionGate.Blocked("校验存在错误"));

            Assert.That(blocked.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Rejected));
            Assert.That(blocked.Reason, Is.EqualTo("校验存在错误"));
            AssertNoCommands(blocked);
            Assert.That(blocked.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(blocked.HasCommand(ActPreviewRoundCommand.CaptureBaseline), Is.False);
            Assert.That(blocked.After, Is.EqualTo(blocked.Before));
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.True, "被校验拒绝的播放不得结束当前有效轮。");
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(model.RoundSerial, Is.EqualTo(1));

            var resume = model.Play();
            Assert.That(resume.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(resume, ActPreviewRoundCommand.KeepRound);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.RoundSerial, Is.EqualTo(1));
        }

        [Test]
        public void Scrub_BlockedWhilePlaying_DoesNotEndOrAlterCurrentRound()
        {
            var model = PlayingModel(TargetA);

            var blocked = model.Scrub(ActPreviewActionGate.Blocked("当前 Act 时长为 0"));

            Assert.That(blocked.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Rejected));
            AssertNoCommands(blocked);
            Assert.That(blocked.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(blocked.After, Is.EqualTo(blocked.Before));
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.True);
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(model.RoundSerial, Is.EqualTo(1));

            var stop = model.Stop();
            Assert.That(stop.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                stop,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
        }

        [Test]
        public void Play_BlockedWhileCompleted_DoesNotEndOrAlterCurrentRound()
        {
            var model = PlayingModel(TargetA);
            model.NotifyPlaybackCompleted(1);

            var blocked = model.Play(ActPreviewActionGate.Blocked("校验存在错误"));

            Assert.That(blocked.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Rejected));
            AssertNoCommands(blocked);
            Assert.That(blocked.HasCommand(ActPreviewRoundCommand.RestoreBaseline), Is.False);
            Assert.That(blocked.After, Is.EqualTo(blocked.Before));
            Assert.That(model.TargetToken, Is.EqualTo(TargetA));
            Assert.That(model.IsRoundOpen, Is.True, "完成态下被拒绝的播放仍不得结束当前轮。");
            Assert.That(model.HasBaseline, Is.True);
            Assert.That(model.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed));
            Assert.That(model.RoundSerial, Is.EqualTo(1));

            var stop = model.Stop();
            Assert.That(stop.Outcome, Is.EqualTo(ActPreviewRoundOutcome.Accepted));
            AssertCommands(
                stop,
                ActPreviewRoundCommand.EndRound,
                ActPreviewRoundCommand.CleanupTemporaryFacilities,
                ActPreviewRoundCommand.RestoreBaseline,
                ActPreviewRoundCommand.ResetTimeToZero,
                ActPreviewRoundCommand.KeepTarget);
            Assert.That(stop.After.IsRoundOpen, Is.False);
            Assert.That(stop.After.HasBaseline, Is.False);
        }

        [Test]
        public void Scrub_WhenTargetCleared_IsRejectedWithoutStartingRound()
        {
            var model = PlayingModel(TargetA);
            model.ClearTarget();

            var scrub = model.Scrub();

            AssertRejectedNoSideEffects(scrub, model);
            Assert.That(model.IsRoundOpen, Is.False);
            Assert.That(model.HasBaseline, Is.False);
            Assert.That(model.TargetToken, Is.Null);
        }
    }
}
