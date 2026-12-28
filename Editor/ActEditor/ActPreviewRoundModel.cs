using System;
using System.Collections.Generic;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 预览轮次纯状态模型：只决定何时取基线、何时保持本轮、何时结束并还原本轮目标、何时只清理不还原、
    /// 何时归零时间、何时清目标或保留目标，并以有序命令交给接入层执行。
    /// 模型不持有任何引擎对象，不抓取字段快照，不写入字段，不调用真实运行时组件／节点，不写撤销记录或脏标记，也不操作场景或编辑器生命周期；
    /// 这些实际副作用由 07／08／09／10 的编辑器接入层按 <see cref="ActPreviewRoundDecision.Commands"/> 顺序完成。
    /// Pure preview-round policy model. It only emits ordered decisions / side-effect commands; it never touches engine objects,
    /// snapshots, editor history, scenes or the editor application loop.
    /// </summary>
    /// <remarks>
    /// <para><b>「本轮仍在」独立于求值器是否在播放：</b><see cref="IsRoundOpen"/> 与 <see cref="HasBaseline"/> 在本轮内始终为 true，
    /// 无论 <see cref="PlaybackPhase"/> 是 Playing、Paused、Completed 还是 Failed。自然播完停在末帧仍是未结束的一轮；
    /// 只有 Stop、换目标、清目标、切 Act、离场、关窗、改路径、退出 Play 这类真正结束本轮的动作才会发出
    /// EndRound（并按规则搭配 RestoreBaseline / CleanupTemporaryFacilities），随后本轮才关闭、基线才丢弃。</para>
    /// <para><b>目标与 Act 身份：</b>模型只保存调用方给的不透明字符串 token（例如实例身份或路径），从不解析引擎对象。
    /// 目标是否合法、是否仍在当前专用场景，由接入层校验后用 <see cref="RejectTargetAssignment"/>、<see cref="SelectTarget"/>、
    /// <see cref="ChangeAct"/> 的 targetStillValid、<see cref="ExitPlay"/> 的 targetStillValid 表达。</para>
    /// <para><b>Play 域结束的区别：</b>Play 域内点停止与 EditMode 停止一致：结束本轮、清理临时设施、按基线还原、归零、保留目标。
    /// 退出 Play、以及在 Play 域内切走/关闭专用场景、关窗、重载、改路径时不发出 RestoreBaseline：
    /// 退出 Play 时由引擎自行恢复场景，窗口不再套一层快照还原，也不把 Play 结果带回 EditMode；只发出清理、归零与目标保留/清空。</para>
    /// <para><b>迟到通知：</b>每开始新一轮 <see cref="RoundSerial"/> 递增且永不复用。运行时的播完/失败/回绕通知必须携带其所属轮开始时
    /// 取得的序号；序号不匹配或本轮已结束时返回 Unchanged，不重复还原、不关闭新轮、不污染新基线。</para>
    /// <para><b>线程与分配：</b>仅限编辑器主线程、只在用户动作与轮边界调用，不进入逐帧求值路径；每次决策会分配小型快照/命令数组。</para>
    /// </remarks>
    public sealed class ActPreviewRoundModel
    {
        private static readonly ActPreviewRoundCommand[] NoCommands = new ActPreviewRoundCommand[0];
        private static readonly ActPreviewRoundCommand[] KeepRoundCommands = { ActPreviewRoundCommand.KeepRound };
        private static readonly ActPreviewRoundCommand[] KeepRoundAndResetTimeCommands =
        {
            ActPreviewRoundCommand.KeepRound,
            ActPreviewRoundCommand.ResetTimeToZero
        };
        private static readonly ActPreviewRoundCommand[] StartRoundCommands =
        {
            ActPreviewRoundCommand.CaptureBaseline,
            ActPreviewRoundCommand.StartRound
        };
        private static readonly ActPreviewRoundCommand[] StopCommands =
        {
            ActPreviewRoundCommand.EndRound,
            ActPreviewRoundCommand.CleanupTemporaryFacilities,
            ActPreviewRoundCommand.RestoreBaseline,
            ActPreviewRoundCommand.ResetTimeToZero,
            ActPreviewRoundCommand.KeepTarget
        };

        private ActPreviewDomain _domain = ActPreviewDomain.EditMode;
        private bool _sceneActive;
        private string _actToken;
        private string _targetToken;
        private bool _roundOpen;
        private int _roundSerial;
        private ActPreviewPlaybackPhase _phase = ActPreviewPlaybackPhase.Stopped;

        /// <summary>
        /// 创建轮次模型，初始在 EditMode 域、空闲、无目标、无基线、轮次序号 0。
        /// Creates a model starting idle in EditMode with no target, no baseline and round serial 0.
        /// </summary>
        /// <param name="initialActToken">当前已打开的 Act 标识；null / 空白表示没有 Act。Opaque current Act token.</param>
        /// <param name="dedicatedSceneActive">
        /// 专用 ACT 预览场景当前是否已加载且为活动场景。默认 true 便于纯模型测试；接入层应传入真实活动状态，
        /// 之后由 Enter/Leave 通知驱动。Whether the dedicated preview scene is active; callers should pass the real state.
        /// </param>
        public ActPreviewRoundModel(string initialActToken = null, bool dedicatedSceneActive = true)
        {
            _actToken = NormalizeToken(initialActToken);
            _sceneActive = dedicatedSceneActive;
        }

        // ------------------------------------------------------------------ 只读状态

        /// <summary>当前完整状态的不可变快照。Immutable snapshot of the current state.</summary>
        public ActPreviewRoundState State => Snapshot();

        /// <summary>当前所在域。Current domain.</summary>
        public ActPreviewDomain Domain => _domain;

        /// <summary>专用 ACT 预览场景当前是否活动。Whether the dedicated preview scene is active.</summary>
        public bool IsDedicatedSceneActive => _sceneActive;

        /// <summary>当前 Act 标识；null 表示没有 Act。Opaque current Act token.</summary>
        public string ActToken => _actToken;

        /// <summary>当前目标标识；null 表示没有目标。Opaque current target token.</summary>
        public string TargetToken => _targetToken;

        /// <summary>本轮是否仍在（未结束）。自然播完或失败仍为 true。Whether the round is still open.</summary>
        public bool IsRoundOpen => _roundOpen;

        /// <summary>原基线是否仍保留；与 <see cref="IsRoundOpen"/> 同义。Whether the baseline is retained.</summary>
        public bool HasBaseline => _roundOpen;

        /// <summary>轮次序号：每开始新一轮递增，结束本轮后保留最后值、永不复用。Strictly increasing round serial.</summary>
        public int RoundSerial => _roundSerial;

        /// <summary>本轮内求值器瞬时阶段。Evaluator phase within the open round.</summary>
        public ActPreviewPlaybackPhase PlaybackPhase => _phase;

        // ------------------------------------------------------------------ 目标选择

        /// <summary>
        /// 选中或切换到另一个<b>有效</b>目标（调用方已完成“属于当前活动专用场景的游戏对象”校验）。
        /// 空闲时只改目标，不取基线、不开始本轮；目标未变化时幂等无操作，不结束当前有效轮。
        /// 换成另一个目标时，若当前有未结束的本轮：先结束会话、清理临时设施、按基线还原旧目标、时间归 0，再选中新目标；
        /// 新目标没有基线，等它的首个有效播放/擦洗才取。新目标不被任何还原命令触碰。
        /// Selects a valid target. Replacing a different target ends/restores the old round first; the new target has no baseline.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="targetToken"/> 为 null、空串或纯空白；清空目标请调用 <see cref="ClearTarget"/>。</exception>
        public ActPreviewRoundDecision SelectTarget(string targetToken)
        {
            if (string.IsNullOrWhiteSpace(targetToken))
            {
                throw new ArgumentException("预览目标 token 不能为 null、空串或纯空白；清空目标请调用 ClearTarget()。", nameof(targetToken));
            }

            var before = Snapshot();
            if (!_sceneActive)
            {
                return Reject(ActPreviewRoundAction.SelectTarget, before, "专用预览场景未激活，不能选择预览目标。");
            }

            if (string.Equals(_targetToken, targetToken, StringComparison.Ordinal))
            {
                return Unchanged(ActPreviewRoundAction.SelectTarget, before, "目标未变化，保持当前目标、本轮与原基线。");
            }

            var commands = new List<ActPreviewRoundCommand>();
            if (_roundOpen)
            {
                commands.Add(ActPreviewRoundCommand.EndRound);
                commands.Add(ActPreviewRoundCommand.CleanupTemporaryFacilities);
                commands.Add(ActPreviewRoundCommand.RestoreBaseline);
            }

            if (_roundOpen || _targetToken != null)
            {
                commands.Add(ActPreviewRoundCommand.ResetTimeToZero);
            }

            _targetToken = targetToken;
            if (_roundOpen)
            {
                _roundOpen = false;
                _phase = ActPreviewPlaybackPhase.Stopped;
            }

            return Accept(ActPreviewRoundAction.SelectTarget, before, commands.ToArray());
        }

        /// <summary>
        /// 通知一次无效的目标赋值（例如其他活动场景里的对象、工程内预制体资产、非游戏对象）。
        /// 拒绝且不改任何状态：当前有效目标、未结束的本轮、原基线与时间都不动；不产生还原或取基线。
        /// Rejects an invalid target assignment without touching the current valid round / target / baseline.
        /// </summary>
        public ActPreviewRoundDecision RejectTargetAssignment(string reason = null)
        {
            var before = Snapshot();
            return Reject(
                ActPreviewRoundAction.RejectTargetAssignment,
                before,
                string.IsNullOrEmpty(reason) ? "预览目标无效，已拒绝赋值；当前目标、本轮与基线保持原样。" : reason);
        }

        /// <summary>
        /// 清空目标。当前没有目标时幂等无操作；有未结束的本轮时先结束会话、清理临时设施、按基线还原旧目标、时间归 0、清目标；
        /// 仅有目标而无未结束的本轮时只归零时间并清目标，不还原、不取基线。保留当前 Act 与所在域。
        /// Clears the target; restores the old round first when one is open.
        /// </summary>
        public ActPreviewRoundDecision ClearTarget()
        {
            var before = Snapshot();
            if (_targetToken == null && !_roundOpen)
            {
                return Unchanged(ActPreviewRoundAction.ClearTarget, before, "当前没有目标，清目标是幂等空操作。");
            }

            var commands = new List<ActPreviewRoundCommand>();
            if (_roundOpen)
            {
                commands.Add(ActPreviewRoundCommand.EndRound);
                commands.Add(ActPreviewRoundCommand.CleanupTemporaryFacilities);
                commands.Add(ActPreviewRoundCommand.RestoreBaseline);
            }

            commands.Add(ActPreviewRoundCommand.ResetTimeToZero);
            commands.Add(ActPreviewRoundCommand.ClearTarget);

            _targetToken = null;
            if (_roundOpen)
            {
                _roundOpen = false;
                _phase = ActPreviewPlaybackPhase.Stopped;
            }

            return Accept(ActPreviewRoundAction.ClearTarget, before, commands.ToArray());
        }

        // ------------------------------------------------------------------ 播放 / 擦洗

        /// <summary>允许门禁下的播放/继续/完成后重播。Plays with an allowed gate.</summary>
        public ActPreviewRoundDecision Play()
        {
            return Play(ActPreviewActionGate.Allowed);
        }

        /// <summary>
        /// 播放/继续/完成后再次播放。
        /// 无未结束的本轮且门禁允许、有目标、有 Act、专用场景活动：先取基线再开轮（命令顺序 CaptureBaseline → StartRound），
        /// 从 0 开始推进；被门禁拒绝、无目标、无 Act、场景未激活时拒绝且不开始轮、不改当前状态。
        /// 已有未结束的本轮时：暂停后继续只发出 KeepRound（不归零）；完成态或失败态再次播放同一轮，发出 KeepRound + ResetTimeToZero
        /// 从 0 重播，不重取基线、不还原目标；正在播放时重复播放为幂等空操作。
        /// Plays / resumes / replays. First valid play captures the baseline before starting the round; replay after completion keeps the round.
        /// </summary>
        public ActPreviewRoundDecision Play(ActPreviewActionGate gate)
        {
            var before = Snapshot();
            var rejection = CheckPreviewGate(ActPreviewRoundAction.Play, before, gate, "播放");
            if (rejection != null)
            {
                return rejection;
            }

            if (_roundOpen)
            {
                var previousPhase = _phase;
                if (previousPhase == ActPreviewPlaybackPhase.Playing)
                {
                    return Unchanged(ActPreviewRoundAction.Play, before, "本轮正在播放，重复播放是幂等空操作，保持本轮与原基线。");
                }

                _phase = ActPreviewPlaybackPhase.Playing;
                if (previousPhase == ActPreviewPlaybackPhase.Paused)
                {
                    return Accept(ActPreviewRoundAction.Play, before, KeepRoundCommands);
                }

                // 自然播完（Completed）或失败（Failed）后再次播放：仍是同一轮、同一基线，只从 0 重播。
                return Accept(ActPreviewRoundAction.Play, before, KeepRoundAndResetTimeCommands);
            }

            _roundOpen = true;
            _roundSerial++;
            _phase = ActPreviewPlaybackPhase.Playing;
            return Accept(ActPreviewRoundAction.Play, before, StartRoundCommands);
        }

        /// <summary>
        /// 暂停：仅在本轮正在播放时有效，发出 KeepRound 且不重取基线、不还原；其它情况（无轮、已暂停、完成态等）为幂等空操作。
        /// Pauses only while playing; never recaptures or restores.
        /// </summary>
        public ActPreviewRoundDecision Pause()
        {
            var before = Snapshot();
            if (!_roundOpen)
            {
                return Unchanged(ActPreviewRoundAction.Pause, before, "本轮尚未开始或已结束，暂停是空操作。");
            }

            if (_phase != ActPreviewPlaybackPhase.Playing)
            {
                return Unchanged(ActPreviewRoundAction.Pause, before, "本轮当前不在播放，暂停是空操作，保持本轮与原基线。");
            }

            _phase = ActPreviewPlaybackPhase.Paused;
            return Accept(ActPreviewRoundAction.Pause, before, KeepRoundCommands);
        }

        /// <summary>
        /// 继续：仅在本轮已暂停时有效，发出 KeepRound，从当前时间继续，不重取基线、不还原、不归零时间。
        /// 完成后重播请用 <see cref="Play()"/>；无轮或未暂停时为幂等空操作。
        /// Resumes a paused round only; keeps the original baseline and current time.
        /// </summary>
        public ActPreviewRoundDecision Resume()
        {
            var before = Snapshot();
            if (!_roundOpen)
            {
                return Unchanged(ActPreviewRoundAction.Resume, before, "没有未结束的本轮，继续是空操作；开始预览请调用 Play 或 Scrub。");
            }

            if (_phase != ActPreviewPlaybackPhase.Paused)
            {
                return Unchanged(ActPreviewRoundAction.Resume, before, "本轮当前未暂停，继续是空操作，保持本轮与原基线。");
            }

            _phase = ActPreviewPlaybackPhase.Playing;
            return Accept(ActPreviewRoundAction.Resume, before, KeepRoundCommands);
        }

        /// <summary>
        /// 改速度：速度值由接入层保存与钳制。本轮未结束时发出 KeepRound（不重取基线、不还原）；
        /// 本轮未开始或已结束时为空操作，不取基线、不开始本轮。
        /// Speed itself is stored by the caller; keeps the round open without recapturing or restoring.
        /// </summary>
        public ActPreviewRoundDecision SetSpeed(float speed)
        {
            _ = speed;
            var before = Snapshot();
            if (!_roundOpen)
            {
                return Unchanged(ActPreviewRoundAction.SetSpeed, before, "本轮尚未开始，调速不取基线、不开始本轮；速度值由接入层保存。");
            }

            return Accept(ActPreviewRoundAction.SetSpeed, before, KeepRoundCommands);
        }

        /// <summary>
        /// 切循环：循环标志由接入层保存并应用。本轮未结束时发出 KeepRound（不重取基线、不还原）；
        /// 本轮未开始或已结束时为空操作，不取基线、不开始本轮。
        /// Loop flag itself is stored by the caller; keeps the round open without recapturing or restoring.
        /// </summary>
        public ActPreviewRoundDecision SetLoop(bool loop)
        {
            _ = loop;
            var before = Snapshot();
            if (!_roundOpen)
            {
                return Unchanged(ActPreviewRoundAction.SetLoop, before, "本轮尚未开始，切循环不取基线、不开始本轮；循环标志由接入层保存。");
            }

            return Accept(ActPreviewRoundAction.SetLoop, before, KeepRoundCommands);
        }

        /// <summary>允许门禁下的擦洗。Scrubs with an allowed gate.</summary>
        public ActPreviewRoundDecision Scrub()
        {
            return Scrub(ActPreviewActionGate.Allowed);
        }

        /// <summary>
        /// 拖动/定位擦洗（有效擦洗）。
        /// 无未结束的本轮且门禁允许、有目标、有 Act、专用场景活动：先取基线再开轮（CaptureBaseline → StartRound），
        /// 以暂停态停在目标时间；被拒绝时不开始轮、不破坏当前有效轮。
        /// 已有未结束的本轮时：发出 KeepRound，不重取基线、不还原；擦洗会把瞬时阶段置为 Paused（播放中擦洗同样先停自动推进），
        /// 无论本轮此前是 Playing、Paused、Completed 还是 Failed。
        /// Scrub starts a new paused round from idle or keeps the existing round, never recapturing or restoring.
        /// </summary>
        public ActPreviewRoundDecision Scrub(ActPreviewActionGate gate)
        {
            var before = Snapshot();
            var rejection = CheckPreviewGate(ActPreviewRoundAction.Scrub, before, gate, "擦洗");
            if (rejection != null)
            {
                return rejection;
            }

            if (_roundOpen)
            {
                _phase = ActPreviewPlaybackPhase.Paused;
                return Accept(ActPreviewRoundAction.Scrub, before, KeepRoundCommands);
            }

            _roundOpen = true;
            _roundSerial++;
            _phase = ActPreviewPlaybackPhase.Paused;
            return Accept(ActPreviewRoundAction.Scrub, before, StartRoundCommands);
        }

        // ------------------------------------------------------------------ 运行时通知（须携带轮次序号）

        /// <summary>
        /// 循环回绕通知：本轮仍存活时发出 KeepRound，不重取基线、不还原；无轮或序号不匹配（迟到旧通知）时忽略。
        /// Loop wrap keeps the round and baseline; stale or late notifications are ignored.
        /// </summary>
        public ActPreviewRoundDecision NotifyLoopWrapped(int roundSerial)
        {
            var before = Snapshot();
            if (!_roundOpen || roundSerial != _roundSerial)
            {
                return Unchanged(ActPreviewRoundAction.LoopWrapped, before, "没有序号匹配的未结束本轮，迟到的循环回绕通知被忽略，不取基线也不还原。");
            }

            return Accept(ActPreviewRoundAction.LoopWrapped, before, KeepRoundCommands);
        }

        /// <summary>
        /// 自然播完通知：本轮停在末帧进入 Completed，但<b>仍是一轮未结束的预览</b>，原基线继续保留；发出 KeepRound，不还原、不归零。
        /// 无轮、序号不匹配（旧轮迟到通知）或重复播完时忽略，不开始新轮、不还原。
        /// Natural completion keeps the round open and baseline retained; only an explicit ending action later restores.
        /// </summary>
        public ActPreviewRoundDecision NotifyPlaybackCompleted(int roundSerial)
        {
            var before = Snapshot();
            if (!_roundOpen || roundSerial != _roundSerial)
            {
                return Unchanged(ActPreviewRoundAction.PlaybackCompleted, before, "没有序号匹配的未结束本轮，迟到的播完通知被忽略，不取基线也不还原。");
            }

            if (_phase == ActPreviewPlaybackPhase.Completed)
            {
                return Unchanged(ActPreviewRoundAction.PlaybackCompleted, before, "本轮已处于完成态，重复播完通知被忽略，保持本轮与原基线。");
            }

            _phase = ActPreviewPlaybackPhase.Completed;
            return Accept(ActPreviewRoundAction.PlaybackCompleted, before, KeepRoundCommands);
        }

        /// <summary>
        /// 求值失败通知：本轮进入 Failed，但仍未结束、原基线仍保留；发出 KeepRound，不还原。
        /// 之后点停止仍按原基线还原；无轮、序号不匹配或重复失败通知被忽略。
        /// Playback failure keeps the round open and the baseline retained.
        /// </summary>
        public ActPreviewRoundDecision NotifyPlaybackFailed(int roundSerial)
        {
            var before = Snapshot();
            if (!_roundOpen || roundSerial != _roundSerial)
            {
                return Unchanged(ActPreviewRoundAction.PlaybackFailed, before, "没有序号匹配的未结束本轮，迟到的失败通知被忽略，不取基线也不还原。");
            }

            if (_phase == ActPreviewPlaybackPhase.Failed)
            {
                return Unchanged(ActPreviewRoundAction.PlaybackFailed, before, "本轮已处于失败态，重复失败通知被忽略，保持本轮与原基线。");
            }

            _phase = ActPreviewPlaybackPhase.Failed;
            return Accept(ActPreviewRoundAction.PlaybackFailed, before, KeepRoundCommands);
        }

        // ------------------------------------------------------------------ 停止

        /// <summary>
        /// 停止：仅当本轮未结束时生效。按序发出：结束会话 → 清理临时设施 → 按本轮基线还原目标根 → 时间归 0 → 保留目标选择。
        /// 本轮关闭、基线丢弃，目标与当前 Act 保留；下一轮首次有效播放/擦洗才会重新取基线（取目标当时状态）。
        /// 无未结束的本轮（从未开始、已停止、重复停止、已离场等）时为幂等空操作：不还原、不归零、不取基线。
        /// Stops the open round, restores its baseline, zeroes time and keeps the target; idempotent when no round is open.
        /// </summary>
        public ActPreviewRoundDecision Stop()
        {
            var before = Snapshot();
            if (!_roundOpen)
            {
                return Unchanged(ActPreviewRoundAction.Stop, before, "没有未结束的本轮，停止是幂等空操作：不还原、不归零、不取基线。");
            }

            _roundOpen = false;
            _phase = ActPreviewPlaybackPhase.Stopped;
            return Accept(ActPreviewRoundAction.Stop, before, StopCommands);
        }

        // ------------------------------------------------------------------ 切换 Act / 场景 / 路径 / 窗口

        /// <summary>
        /// 切换当前 Act。传入标识与当前相同（含同为 null/空白）时幂等空操作，不结束本轮。
        /// 变化时：先结束本轮、清理临时设施、还原旧轮目标、时间归 0；目标若仍有效（<paramref name="targetStillValid"/>）则保留，
        /// 否则清空目标；当前 Act 换成新值。之后的新轮才从新 Act 取基线。无未结束的本轮时只归零时间并按有效性保留/清空目标，不还原、不取基线。
        /// Changes the active Act: ends/restores an open round, zeroes time, keeps a still-valid target (or clears it), then switches.
        /// </summary>
        /// <param name="newActToken">新的 Act 标识；null / 空白表示清空当前 Act。New Act token, null/blank means no Act.</param>
        /// <param name="targetStillValid">原目标是否仍在当前专用场景中；false 时清空目标。Whether the old target is still valid in the dedicated scene.</param>
        public ActPreviewRoundDecision ChangeAct(string newActToken, bool targetStillValid = true)
        {
            var before = Snapshot();
            var normalized = NormalizeToken(newActToken);
            if (string.Equals(_actToken, normalized, StringComparison.Ordinal))
            {
                return Unchanged(ActPreviewRoundAction.ChangeAct, before, "当前 Act 未变化，保持本轮、原基线与目标。");
            }

            var commands = new List<ActPreviewRoundCommand>();
            if (_roundOpen)
            {
                commands.Add(ActPreviewRoundCommand.EndRound);
                commands.Add(ActPreviewRoundCommand.CleanupTemporaryFacilities);
                commands.Add(ActPreviewRoundCommand.RestoreBaseline);
            }

            commands.Add(ActPreviewRoundCommand.ResetTimeToZero);
            if (_targetToken != null)
            {
                commands.Add(targetStillValid ? ActPreviewRoundCommand.KeepTarget : ActPreviewRoundCommand.ClearTarget);
            }

            _actToken = normalized;
            if (!targetStillValid)
            {
                _targetToken = null;
            }

            if (_roundOpen)
            {
                _roundOpen = false;
                _phase = ActPreviewPlaybackPhase.Stopped;
            }

            return Accept(ActPreviewRoundAction.ChangeAct, before, commands.ToArray());
        }

        /// <summary>
        /// 切走专用 ACT 场景（另一个场景变为活动场景）。结束并还原 EditMode 下未结束的本轮（Play 域内不套快照还原）、清理临时设施、
        /// 时间归 0、清空目标、保留当前 Act；场景标记为非活动。重复通知幂等。切回请用 <see cref="EnterDedicatedScene"/>，不会自动开始或对旧目标求值。
        /// Leaves the dedicated scene: ends/restores the round, zeroes time, clears target, keeps current Act.
        /// </summary>
        public ActPreviewRoundDecision LeaveDedicatedScene()
        {
            return LeaveScene(ActPreviewRoundAction.LeaveDedicatedScene);
        }

        /// <summary>
        /// 关闭专用 ACT 场景：与 <see cref="LeaveDedicatedScene"/> 相同的结果与命令（EditMode 下结束并还原本轮、归零、清目标、保留 Act；
        /// Play 域下只结束、清理、归零、清目标，不套快照还原）。重复通知幂等。
        /// Closes the dedicated scene; same transition as leaving it.
        /// </summary>
        public ActPreviewRoundDecision CloseDedicatedScene()
        {
            return LeaveScene(ActPreviewRoundAction.CloseDedicatedScene);
        }

        /// <summary>
        /// 进入/切回专用 ACT 场景。只把场景标为活动，不取基线、不开始本轮、不恢复旧目标（离场时已清空）、不改当前 Act；
        /// 已是活动场景时幂等空操作。之后必须重新选目标并执行有效播放/擦洗。
        /// Marks the dedicated scene active; never auto-starts, recaptures or restores an old target.
        /// </summary>
        public ActPreviewRoundDecision EnterDedicatedScene()
        {
            var before = Snapshot();
            if (_sceneActive)
            {
                return Unchanged(ActPreviewRoundAction.EnterDedicatedScene, before, "专用预览场景已处于活动状态；切回不会自动开始预览、取基线或恢复旧目标。");
            }

            _sceneActive = true;
            return Accept(ActPreviewRoundAction.EnterDedicatedScene, before, NoCommands);
        }

        /// <summary>
        /// 配置的专用场景路径改变（新路径场景尚未进入）。旧路径下已加载的场景不再被认作专用场景：
        /// 结束并还原旧轮（EditMode）、清理临时设施、归零时间、清空目标、标记场景非活动、保留当前 Act；旧目标失效且不能带到新路径。
        /// 之后需进入新路径场景并重新选目标。当前已非活动且无目标、无未结束本轮时幂等空操作（路径变化没有需要结束的预览）。
        /// Handles a dedicated scene path change: ends/restores the old round, invalidates the old target, deactivates the scene.
        /// </summary>
        public ActPreviewRoundDecision ChangeScenePath()
        {
            var before = Snapshot();
            if (!_sceneActive && _targetToken == null && !_roundOpen)
            {
                return Unchanged(ActPreviewRoundAction.ChangeScenePath, before, "旧专用场景已不在活动状态且没有目标或未结束的本轮，路径变化没有需要结束的预览。");
            }

            var commands = new List<ActPreviewRoundCommand>();
            if (_roundOpen)
            {
                commands.Add(ActPreviewRoundCommand.EndRound);
                commands.Add(ActPreviewRoundCommand.CleanupTemporaryFacilities);
                if (_domain == ActPreviewDomain.EditMode)
                {
                    commands.Add(ActPreviewRoundCommand.RestoreBaseline);
                }
            }

            commands.Add(ActPreviewRoundCommand.ResetTimeToZero);
            if (_targetToken != null)
            {
                commands.Add(ActPreviewRoundCommand.ClearTarget);
            }

            _sceneActive = false;
            _targetToken = null;
            if (_roundOpen)
            {
                _roundOpen = false;
                _phase = ActPreviewPlaybackPhase.Stopped;
            }

            return Accept(ActPreviewRoundAction.ChangeScenePath, before, commands.ToArray());
        }

        /// <summary>
        /// 关闭编辑器窗口。结束并还原本轮（EditMode）、清理临时设施、时间归 0、清空目标；保留当前 Act 与场景活动标记。
        /// Play 域内关窗只结束、清理、归零、清目标，不发出还原命令（退出 Play 时由引擎自行恢复场景）。
        /// 没有未结束的本轮且没有目标时幂等无操作。重新打开窗口由新模型实例从空闲、0 开始。
        /// Closes the editor window: ends/restores the round, cleans up, zeroes time, clears target.
        /// </summary>
        public ActPreviewRoundDecision CloseWindow()
        {
            return CloseOut(ActPreviewRoundAction.CloseWindow);
        }

        /// <summary>
        /// 正常脚本重载：与 <see cref="CloseWindow"/> 相同的收口（结束并还原、清理临时设施、归零、清空目标），重复/无内容时幂等。
        /// Normal script reload: same closeout as <see cref="CloseWindow"/>.
        /// </summary>
        public ActPreviewRoundDecision ReloadScripts()
        {
            return CloseOut(ActPreviewRoundAction.ReloadScripts);
        }

        /// <summary>
        /// 清理窗口（Dispose / OnDisable 等窗口清理入口）：与 <see cref="CloseWindow"/> 相同的收口，保证临时设施与目标状态不残留。
        /// Window cleanup (dispose / disable): same closeout as <see cref="CloseWindow"/>.
        /// </summary>
        public ActPreviewRoundDecision CleanupWindow()
        {
            return CloseOut(ActPreviewRoundAction.CleanupWindow);
        }

        // ------------------------------------------------------------------ Play 往返

        /// <summary>
        /// 进入 Play 模式（窗口按钮或编辑器自带 Play 入口）。EditMode 下若本轮未结束：先结束会话、清理临时设施、按基线还原、
        /// 时间归 0，并保留目标选择（进入 Play 域后由调用方按重载对象身份确认是否仍是同一对象，不是则调用 ClearTarget，无轮时只清目标不还原）；
        /// 然后域切到 Play。若 EditMode 下仅有目标而无未结束本轮：只保留目标，不取基线、不还原。已是 Play 域时幂等空操作，不结束 Play 域内已开始的本轮。
        /// Ends/restores an open EditMode round before entering Play, then switches domain to Play; never auto-starts a round.
        /// </summary>
        public ActPreviewRoundDecision EnterPlay()
        {
            var before = Snapshot();
            if (_domain == ActPreviewDomain.Play)
            {
                return Unchanged(ActPreviewRoundAction.EnterPlay, before, "当前已在 Play 域，重复进入 Play 的通知被忽略，不结束 Play 域内的本轮。");
            }

            var commands = new List<ActPreviewRoundCommand>();
            if (_roundOpen)
            {
                commands.Add(ActPreviewRoundCommand.EndRound);
                commands.Add(ActPreviewRoundCommand.CleanupTemporaryFacilities);
                commands.Add(ActPreviewRoundCommand.RestoreBaseline);
                commands.Add(ActPreviewRoundCommand.ResetTimeToZero);
            }

            if (_targetToken != null)
            {
                commands.Add(ActPreviewRoundCommand.KeepTarget);
            }

            _domain = ActPreviewDomain.Play;
            if (_roundOpen)
            {
                _roundOpen = false;
                _phase = ActPreviewPlaybackPhase.Stopped;
            }

            return Accept(ActPreviewRoundAction.EnterPlay, before, commands.ToArray());
        }

        /// <summary>
        /// 退出 Play 模式（任何退出方式）。Play 域内无论本轮是否开始、是否播放过、是否暂停或自然播完，都统一收口：
        /// 若有未结束的本轮先结束（不发出 RestoreBaseline：引擎自行恢复场景，不把 Play 结果带回 EditMode），随后清理临时设施、时间归 0；
        /// 目标仍为专用场景里同一对象（<paramref name="targetStillValid"/> 为 true）则保留，否则清空；不回放、不自动开始新轮、不取基线。
        /// 域切回 EditMode。当前已是 EditMode 时（重复/迟到退出通知）幂等空操作：不还原、不结束现有 EditMode 轮。
        /// Exits Play: cleans up the Play round without snapshot restore, zeroes time, keeps/clears target by identity, returns to EditMode.
        /// </summary>
        public ActPreviewRoundDecision ExitPlay(bool targetStillValid = true)
        {
            var before = Snapshot();
            if (_domain != ActPreviewDomain.Play)
            {
                return Unchanged(ActPreviewRoundAction.ExitPlay, before, "当前不在 Play 域，迟到的退出 Play 通知被忽略，不还原也不结束现有 EditMode 轮。");
            }

            var commands = new List<ActPreviewRoundCommand>();
            if (_roundOpen)
            {
                commands.Add(ActPreviewRoundCommand.EndRound);
            }

            commands.Add(ActPreviewRoundCommand.CleanupTemporaryFacilities);
            commands.Add(ActPreviewRoundCommand.ResetTimeToZero);
            if (_targetToken != null)
            {
                commands.Add(targetStillValid ? ActPreviewRoundCommand.KeepTarget : ActPreviewRoundCommand.ClearTarget);
            }

            _domain = ActPreviewDomain.EditMode;
            if (!targetStillValid)
            {
                _targetToken = null;
            }

            if (_roundOpen)
            {
                _roundOpen = false;
                _phase = ActPreviewPlaybackPhase.Stopped;
            }

            return Accept(ActPreviewRoundAction.ExitPlay, before, commands.ToArray());
        }

        // ------------------------------------------------------------------ 私有辅助

        private ActPreviewRoundDecision LeaveScene(ActPreviewRoundAction action)
        {
            var before = Snapshot();
            if (!_sceneActive)
            {
                return Unchanged(action, before, "专用预览场景已不处于活动状态，重复切走/关闭通知被忽略，不还原也不取基线。");
            }

            var commands = new List<ActPreviewRoundCommand>();
            if (_roundOpen)
            {
                commands.Add(ActPreviewRoundCommand.EndRound);
                commands.Add(ActPreviewRoundCommand.CleanupTemporaryFacilities);
                if (_domain == ActPreviewDomain.EditMode)
                {
                    commands.Add(ActPreviewRoundCommand.RestoreBaseline);
                }
            }

            commands.Add(ActPreviewRoundCommand.ResetTimeToZero);
            if (_targetToken != null)
            {
                commands.Add(ActPreviewRoundCommand.ClearTarget);
            }

            _sceneActive = false;
            _targetToken = null;
            if (_roundOpen)
            {
                _roundOpen = false;
                _phase = ActPreviewPlaybackPhase.Stopped;
            }

            return Accept(action, before, commands.ToArray());
        }

        private ActPreviewRoundDecision CloseOut(ActPreviewRoundAction action)
        {
            var before = Snapshot();
            if (!_roundOpen && _targetToken == null)
            {
                return Unchanged(action, before, "窗口没有未结束的本轮或目标，关窗/重载清理是幂等空操作。");
            }

            var commands = new List<ActPreviewRoundCommand>();
            if (_roundOpen)
            {
                commands.Add(ActPreviewRoundCommand.EndRound);
            }

            // 关窗/重载总是要求清理临时设施（即使本轮已自然结束或从未播放），保证临时挂载与回调不残留。
            commands.Add(ActPreviewRoundCommand.CleanupTemporaryFacilities);
            if (_roundOpen && _domain == ActPreviewDomain.EditMode)
            {
                commands.Add(ActPreviewRoundCommand.RestoreBaseline);
            }

            commands.Add(ActPreviewRoundCommand.ResetTimeToZero);
            if (_targetToken != null)
            {
                commands.Add(ActPreviewRoundCommand.ClearTarget);
            }

            _targetToken = null;
            if (_roundOpen)
            {
                _roundOpen = false;
                _phase = ActPreviewPlaybackPhase.Stopped;
            }

            return Accept(action, before, commands.ToArray());
        }

        private ActPreviewRoundDecision CheckPreviewGate(
            ActPreviewRoundAction action,
            ActPreviewRoundState before,
            ActPreviewActionGate gate,
            string verb)
        {
            if (gate.IsBlocked)
            {
                return Reject(action, before, string.IsNullOrEmpty(gate.Reason) ? verb + "被校验或门控拒绝。" : gate.Reason);
            }

            if (!_sceneActive)
            {
                return Reject(action, before, "专用预览场景未激活（未加载、非活动或已切走），不能" + verb + "预览。");
            }

            if (_targetToken == null)
            {
                return Reject(action, before, "未选择预览目标，不能" + verb + "预览。");
            }

            if (_actToken == null)
            {
                return Reject(action, before, "未打开 Act，不能" + verb + "预览。");
            }

            return null;
        }

        private ActPreviewRoundState Snapshot()
        {
            return new ActPreviewRoundState(_domain, _sceneActive, _actToken, _targetToken, _roundOpen, _roundSerial, _phase);
        }

        private ActPreviewRoundDecision Accept(
            ActPreviewRoundAction action,
            ActPreviewRoundState before,
            ActPreviewRoundCommand[] commands,
            string reason = null)
        {
            return new ActPreviewRoundDecision(action, ActPreviewRoundOutcome.Accepted, before, Snapshot(), commands, reason);
        }

        private ActPreviewRoundDecision Reject(ActPreviewRoundAction action, ActPreviewRoundState before, string reason)
        {
            return new ActPreviewRoundDecision(action, ActPreviewRoundOutcome.Rejected, before, Snapshot(), NoCommands, reason);
        }

        private ActPreviewRoundDecision Unchanged(ActPreviewRoundAction action, ActPreviewRoundState before, string reason)
        {
            return new ActPreviewRoundDecision(action, ActPreviewRoundOutcome.Unchanged, before, Snapshot(), NoCommands, reason);
        }

        private static string NormalizeToken(string token)
        {
            return string.IsNullOrWhiteSpace(token) ? null : token;
        }
    }
}
