using System;
using System.Collections.Generic;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>预览轮所处域：EditMode 或 Play 模式。Preview domain.</summary>
    public enum ActPreviewDomain
    {
        /// <summary>EditMode 域（含进入 Play 前的编辑态）。EditMode domain.</summary>
        EditMode = 0,

        /// <summary>Play 模式域。Editor Play mode domain.</summary>
        Play = 1
    }

    /// <summary>
    /// 本轮内求值器的瞬时阶段。它只用于观察与重播判定，<b>不决定「本轮是否仍在」</b>：
    /// 自然播完（<see cref="Completed"/>）或失败（<see cref="Failed"/>）时本轮仍未结束、原基线仍保留；
    /// 只有真正结束本轮的动作才会把阶段置回 <see cref="Stopped"/>、丢弃基线并按需发出还原命令。
    /// Evaluator phase inside a round; completion or failure never closes the round.
    /// </summary>
    public enum ActPreviewPlaybackPhase
    {
        /// <summary>没有未结束的本轮，或本轮刚被结束。No open round / round just ended.</summary>
        Stopped = 0,

        /// <summary>本轮正在按时间推进。Round is playing.</summary>
        Playing = 1,

        /// <summary>本轮已暂停，或本轮由擦洗开启并停在目标时间。Round is paused / held at a scrubbed time.</summary>
        Paused = 2,

        /// <summary>本轮已自然播完并停在末帧；本轮仍未结束，原基线仍保留。Naturally completed; round stays open.</summary>
        Completed = 3,

        /// <summary>本轮求值失败；本轮仍未结束，原基线仍保留，等待停止或下一次动作。Failed; round stays open.</summary>
        Failed = 4
    }

    /// <summary>触发轮次决策的动作或通知。Kind of action / notification handled by the round model.</summary>
    public enum ActPreviewRoundAction
    {
        SelectTarget = 0,
        RejectTargetAssignment = 1,
        ClearTarget = 2,
        Play = 3,
        Pause = 4,
        Resume = 5,
        SetSpeed = 6,
        SetLoop = 7,
        Scrub = 8,
        LoopWrapped = 9,
        PlaybackCompleted = 10,
        PlaybackFailed = 11,
        Stop = 12,
        ChangeAct = 13,
        LeaveDedicatedScene = 14,
        CloseDedicatedScene = 15,
        EnterDedicatedScene = 16,
        ChangeScenePath = 17,
        CloseWindow = 18,
        ReloadScripts = 19,
        CleanupWindow = 20,
        EnterPlay = 21,
        ExitPlay = 22
    }

    /// <summary>决策结果类别。决策不靠异常表达无效动作。</summary>
    public enum ActPreviewRoundOutcome
    {
        /// <summary>有效动作已按决策处理；可能只是要求保持本轮（暂停、继续、调速、循环回绕、播完通知等）。</summary>
        Accepted = 0,

        /// <summary>幂等空操作：没有任何命令、状态不变（重复停止、无轮停止、无目标清目标、同目标重选、迟到通知、重复退出 Play 等）。</summary>
        Unchanged = 1,

        /// <summary>无效动作被拒绝：没有任何命令、状态不变（无目标、无 Act、场景未激活、门禁拒绝、无效目标赋值）。</summary>
        Rejected = 2
    }

    /// <summary>
    /// 轮次模型输出给接入层的副作用命令。接入层必须按 <see cref="ActPreviewRoundDecision.Commands"/> 的顺序执行；
    /// 模型自身不执行其中任何一项。Ordered side-effect commands; the caller executes them in order.
    /// </summary>
    public enum ActPreviewRoundCommand
    {
        /// <summary>在任何求值/写入之前抓取目标根的轮初基线。Capture the target-root baseline before any write/evaluation.</summary>
        CaptureBaseline = 0,

        /// <summary>以刚取得的基线开始新一轮：本轮进入未结束状态，轮次序号递增。Open a new round with the captured baseline.</summary>
        StartRound = 1,

        /// <summary>保持本轮存活并沿用原基线：不重取基线、不还原目标、不结束本轮。Keep the open round and its original baseline.</summary>
        KeepRound = 2,

        /// <summary>结束本轮求值会话并丢弃基线。若需要还原旧目标，另会发出 <see cref="RestoreBaseline"/>。Stop the round session and drop its baseline.</summary>
        EndRound = 3,

        /// <summary>
        /// 清理本轮临时设施：撤销已有运行时组件的临时接管、移除预览临时挂载的运行时组件、解除预览订阅/时钟回调、销毁预览派生的临时对象。
        /// 本命令本身不还原目标根字段（还原由 <see cref="RestoreBaseline"/> 单独表达）。
        /// Clean up temporary facilities only; does not restore the target root.
        /// </summary>
        CleanupTemporaryFacilities = 4,

        /// <summary>按本轮基线还原旧目标根，然后丢弃基线。Restore the old target root from the round baseline and drop it.</summary>
        RestoreBaseline = 5,

        /// <summary>把预览时间归 0。Reset preview time to 0.</summary>
        ResetTimeToZero = 6,

        /// <summary>清空目标选择。Clear the target selection.</summary>
        ClearTarget = 7,

        /// <summary>保留当前目标选择。Keep the target selection.</summary>
        KeepTarget = 8
    }

    /// <summary>
    /// 调用方对一次播放/擦洗的校验结果。模型自己不判断校验错误、空 Act 时长等业务门禁；
    /// 接入层先按现有校验逻辑求出结果，再以 <see cref="Blocked"/> 传入，被拒绝的动作不会开始轮或破坏当前有效轮。
    /// Gate result computed by the caller; the model never evaluates validation itself.
    /// </summary>
    public readonly struct ActPreviewActionGate
    {
        private readonly bool _blocked;
        private readonly string _reason;

        private ActPreviewActionGate(bool blocked, string reason)
        {
            _blocked = blocked;
            _reason = reason;
        }

        /// <summary>是否被拒绝。Whether the action is blocked.</summary>
        public bool IsBlocked => _blocked;

        /// <summary>拒绝原因（接入层可直接展示）。Human-readable rejection reason.</summary>
        public string Reason => _reason;

        /// <summary>允许执行（默认值）。Allows the action.</summary>
        public static ActPreviewActionGate Allowed => new ActPreviewActionGate(false, null);

        /// <summary>拒绝执行并附带原因；原因缺失时使用通用文案。Blocks the action with a reason.</summary>
        public static ActPreviewActionGate Blocked(string reason)
        {
            return new ActPreviewActionGate(true, string.IsNullOrEmpty(reason) ? "动作被校验或门控拒绝。" : reason);
        }
    }

    /// <summary>
    /// 某一时刻的轮次状态不可变快照。接入层与测试只读它，不能通过快照反向改模型。
    /// Immutable snapshot of the round state at one point in time.
    /// </summary>
    public readonly struct ActPreviewRoundState : IEquatable<ActPreviewRoundState>
    {
        internal ActPreviewRoundState(
            ActPreviewDomain domain,
            bool isDedicatedSceneActive,
            string actToken,
            string targetToken,
            bool isRoundOpen,
            int roundSerial,
            ActPreviewPlaybackPhase playbackPhase)
        {
            Domain = domain;
            IsDedicatedSceneActive = isDedicatedSceneActive;
            ActToken = actToken;
            TargetToken = targetToken;
            IsRoundOpen = isRoundOpen;
            RoundSerial = roundSerial;
            PlaybackPhase = playbackPhase;
        }

        /// <summary>当前所在域。Current domain.</summary>
        public ActPreviewDomain Domain { get; }

        /// <summary>专用 ACT 预览场景当前是否已加载且为活动场景（由 Enter/Leave 通知驱动）。Whether the dedicated scene is active.</summary>
        public bool IsDedicatedSceneActive { get; }

        /// <summary>当前 Act 的不透明标识；null 表示未打开 Act。Opaque current Act token; null when none.</summary>
        public string ActToken { get; }

        /// <summary>当前目标的不透明标识；null 表示没有目标。Opaque target token; null when none.</summary>
        public string TargetToken { get; }

        /// <summary>本轮是否仍在（未结束）。自然播完或失败仍为 true；只有结束轮的动作才置 false。Whether the round is still open.</summary>
        public bool IsRoundOpen { get; }

        /// <summary>原基线是否仍保留。与 <see cref="IsRoundOpen"/> 同义：本轮仍在就一直保留原基线。Whether the baseline is retained.</summary>
        public bool HasBaseline => IsRoundOpen;

        /// <summary>是否没有未结束的本轮。Whether there is no open round.</summary>
        public bool IsIdle => !IsRoundOpen;

        /// <summary>
        /// 轮次序号：每开始新一轮递增（从 1 起），结束本轮后保留最后值、永不复用。
        /// 异步回调应携带其所属轮开始时取得的序号调用通知方法，旧轮迟到通知因序号不匹配被忽略。
        /// Strictly increasing round serial; never reused. Runtime callbacks pass the serial captured when their round started.
        /// </summary>
        public int RoundSerial { get; }

        /// <summary>本轮内求值器瞬时阶段；本轮未结束时不会是 <see cref="ActPreviewPlaybackPhase.Stopped"/>。Evaluator phase within the round.</summary>
        public ActPreviewPlaybackPhase PlaybackPhase { get; }

        /// <summary>是否有当前 Act。Whether an Act is open.</summary>
        public bool HasAct => !string.IsNullOrEmpty(ActToken);

        /// <summary>是否有当前目标。Whether a target is selected.</summary>
        public bool HasTarget => !string.IsNullOrEmpty(TargetToken);

        /// <summary>是否处于 Play 域。Whether currently in Play domain.</summary>
        public bool IsPlayDomain => Domain == ActPreviewDomain.Play;

        /// <summary>自然播完之后是否仍是未结束的一轮。Whether the round is completed but still open.</summary>
        public bool IsCompletedRound => IsRoundOpen && PlaybackPhase == ActPreviewPlaybackPhase.Completed;

        public bool Equals(ActPreviewRoundState other)
        {
            return Domain == other.Domain
                && IsDedicatedSceneActive == other.IsDedicatedSceneActive
                && string.Equals(ActToken, other.ActToken, StringComparison.Ordinal)
                && string.Equals(TargetToken, other.TargetToken, StringComparison.Ordinal)
                && IsRoundOpen == other.IsRoundOpen
                && RoundSerial == other.RoundSerial
                && PlaybackPhase == other.PlaybackPhase;
        }

        public override bool Equals(object obj)
        {
            return obj is ActPreviewRoundState && Equals((ActPreviewRoundState)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = (int)Domain;
                hash = (hash * 397) ^ (IsDedicatedSceneActive ? 1 : 0);
                hash = (hash * 397) ^ (ActToken == null ? 0 : StringComparer.Ordinal.GetHashCode(ActToken));
                hash = (hash * 397) ^ (TargetToken == null ? 0 : StringComparer.Ordinal.GetHashCode(TargetToken));
                hash = (hash * 397) ^ (IsRoundOpen ? 1 : 0);
                hash = (hash * 397) ^ RoundSerial;
                hash = (hash * 397) ^ (int)PlaybackPhase;
                return hash;
            }
        }

        public static bool operator ==(ActPreviewRoundState left, ActPreviewRoundState right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(ActPreviewRoundState left, ActPreviewRoundState right)
        {
            return !left.Equals(right);
        }
    }

    /// <summary>
    /// 一次动作/通知的决策结果：动作、结果类别、前后状态快照、按序执行的副作用命令，以及可选原因。
    /// Decision returned for one action / notification.
    /// </summary>
    public sealed class ActPreviewRoundDecision
    {
        private readonly ActPreviewRoundCommand[] _commands;

        internal ActPreviewRoundDecision(
            ActPreviewRoundAction action,
            ActPreviewRoundOutcome outcome,
            ActPreviewRoundState before,
            ActPreviewRoundState after,
            ActPreviewRoundCommand[] commands,
            string reason)
        {
            Action = action;
            Outcome = outcome;
            Before = before;
            After = after;
            _commands = commands == null || commands.Length == 0
                ? new ActPreviewRoundCommand[0]
                : (ActPreviewRoundCommand[])commands.Clone();
            Commands = Array.AsReadOnly(_commands);
            Reason = reason;
        }

        /// <summary>本次决策对应的动作/通知。The action / notification that produced this decision.</summary>
        public ActPreviewRoundAction Action { get; }

        /// <summary>结果类别：Accepted / Unchanged / Rejected。Decision outcome.</summary>
        public ActPreviewRoundOutcome Outcome { get; }

        /// <summary>动作前的状态快照。State before the action.</summary>
        public ActPreviewRoundState Before { get; }

        /// <summary>动作后的状态快照。State after the action.</summary>
        public ActPreviewRoundState After { get; }

        /// <summary>按序执行的副作用命令（只读视图，空表示没有副作用）。Ordered read-only side-effect commands.</summary>
        public IReadOnlyList<ActPreviewRoundCommand> Commands { get; }

        /// <summary>拒绝或空操作的原因；接受类决策通常为 null。Diagnostic reason for rejection / no-op.</summary>
        public string Reason { get; }

        /// <summary>是否被拒绝。Whether the action was rejected.</summary>
        public bool IsRejected => Outcome == ActPreviewRoundOutcome.Rejected;

        /// <summary>是否幂等空操作。Whether the action was an idempotent no-op.</summary>
        public bool IsUnchanged => Outcome == ActPreviewRoundOutcome.Unchanged;

        /// <summary>是否被接受。Whether the action was accepted.</summary>
        public bool IsAccepted => Outcome == ActPreviewRoundOutcome.Accepted;

        /// <summary>命令列表中是否包含指定命令（不关心顺序）。Whether the ordered command list contains the command.</summary>
        public bool HasCommand(ActPreviewRoundCommand command)
        {
            for (var i = 0; i < _commands.Length; i++)
            {
                if (_commands[i] == command)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
