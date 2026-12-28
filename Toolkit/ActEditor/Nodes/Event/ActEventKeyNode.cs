using System;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 事件键节点的触发时机：进入节点区间、离开节点区间，或两者。
    /// When an <see cref="ActEventKeyNode"/> emits its event: on enter, on exit, or both.
    /// </summary>
    public enum ActEventTrigger
    {
        /// <summary>仅在进入 <c>[start, end)</c> 时触发一次。Emit once on enter.</summary>
        Enter = 0,

        /// <summary>仅在离开节点区间时触发一次（边界退出、循环回绕或中途停止）。Emit once on exit.</summary>
        Exit = 1,

        /// <summary>进入与退出各触发一次。Emit once on both enter and exit.</summary>
        Both = 2
    }

    /// <summary>
    /// 「事件 / 事件键」内置节点：在节点进入和/或退出时向 <see cref="ActRunner"/> 派发名称为 <see cref="key"/> 的 C# 事件。
    /// 订阅方用 <see cref="ActRunner.Subscribe"/> 按 key 订阅并收到 <see cref="ActEventContext"/>。自然推进时每次跨越
    /// 触发点只派发一次（静止不重发；循环每轮重新触发）；<c>Seek</c> 默认静默不派发。空 key 校验为 Error。
    /// Built-in event-key node: emits a keyed typed event on enter and/or exit; see <see cref="ActRunner.Subscribe"/>.
    /// </summary>
    [Serializable]
    [ActNode("事件", "事件键",
        Description = "在节点进入和/或退出时向 ActRunner 派发按 key 订阅的 C# 事件。自然推进每次跨越只触发一次，Seek 默认静默。",
        Keywords = "event, key, signal, trigger, 事件, 触发, 回调, 事件键")]
    public sealed class ActEventKeyNode : ActNode
    {
        /// <summary>事件名称（非空字符串）；与 <see cref="ActRunner.Subscribe"/> 的 key 完全相同（区分大小写）。Event key; must be non-empty.</summary>
        public string key = string.Empty;

        /// <summary>触发时机：Enter（开始）、Exit（结束）或 Both（两者）；默认进入时触发一次。When to emit the event.</summary>
        public ActEventTrigger trigger = ActEventTrigger.Enter;

        /// <summary>校验：key 为空白时报 Error；触发时机非法时报 Error。Empty key is a blocking Error.</summary>
        public override void Validate(ActNodeValidationContext context)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                context.Error("事件 key 不能为空");
            }

            if (trigger != ActEventTrigger.Enter && trigger != ActEventTrigger.Exit && trigger != ActEventTrigger.Both)
            {
                context.Error("事件触发时机无效（应为 Enter / Exit / Both）");
            }
        }

        /// <summary>为一次会话创建独立的事件键运行时；不修改节点数据。Creates fresh per-session runtime state.</summary>
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            return new EventKeyRuntime(context, key, trigger);
        }

        private sealed class EventKeyRuntime : ActNodeRuntime
        {
            private readonly ActPlayback _playback;
            private readonly string _key;
            private readonly string _nodeId;
            private readonly ActEventTrigger _trigger;

            public EventKeyRuntime(ActNodeCompileContext context, string key, ActEventTrigger trigger)
            {
                _playback = context != null ? context.Playback : null;
                _key = key;
                _nodeId = context != null && context.Node != null ? context.Node.id : null;
                _trigger = trigger;
            }

            public override void OnEnter(float localTime)
            {
                if (_playback != null && (_trigger == ActEventTrigger.Enter || _trigger == ActEventTrigger.Both))
                {
                    _playback.DispatchEvent(_key, _nodeId, ActEventPhase.Enter, localTime);
                }
            }

            public override void OnExit(float localTime)
            {
                if (_playback != null && (_trigger == ActEventTrigger.Exit || _trigger == ActEventTrigger.Both))
                {
                    _playback.DispatchEvent(_key, _nodeId, ActEventPhase.Exit, localTime);
                }
            }
        }
    }
}
