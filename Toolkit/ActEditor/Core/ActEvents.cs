using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 事件键节点派发事件时的时间相位：进入节点区间或离开节点区间。
    /// Phase of a dispatched event-key event: entering or exiting the node interval.
    /// </summary>
    public enum ActEventPhase
    {
        /// <summary>在节点进入 <c>[start, end)</c> 时派发。Dispatched when the node is entered.</summary>
        Enter = 0,

        /// <summary>在节点离开 <c>[start, end)</c> 时派发。Dispatched when the node is exited.</summary>
        Exit = 1
    }

    /// <summary>
    /// 派发给 <see cref="ActRunner"/> 订阅者的事件上下文（只读值类型，派发时不分配托管内存）。
    /// Immutable-by-convention value passed to event subscribers; dispatching does not allocate.
    /// </summary>
    /// <remarks>
    /// <see cref="Time"/> 是时间轴上的绝对时刻（秒）；<see cref="LocalTime"/> 是节点局部时间（0..length）。
    /// 事件键节点在进入时给出 <see cref="Time"/> = start、<see cref="LocalTime"/> = 0；在边界退出时给出
    /// Time = end、LocalTime = length；中途 Stop 时给出 Time = 停止时刻、LocalTime = 当前局部时间。
    /// Seek 默认静默；显式 <c>Seek(time, dispatchEvents: true)</c> 时给出按时间顺序跨越的边界时刻。
    /// </remarks>
    [System.CLSCompliant(false)]
    public readonly struct ActEventContext
    {
        /// <summary>事件键节点的 <c>key</c>（与 <see cref="ActRunner.Subscribe"/> 的 key 相同）。The event key.</summary>
        public string Key { get; }

        /// <summary>触发事件的节点 id。Id of the node that emitted the event.</summary>
        public string NodeId { get; }

        /// <summary>进入或退出相位。Whether the node was entered or exited.</summary>
        public ActEventPhase Phase { get; }

        /// <summary>事件在时间轴上的绝对时刻（秒）。Absolute timeline time of the event in seconds.</summary>
        public float Time { get; }

        /// <summary>事件发生时的节点局部时间（秒，0..length）。Local node time of the event in seconds.</summary>
        public float LocalTime { get; }

        /// <summary>正在播放的 Runner；纯内核测试中可能为 null。Owning runner, or null when the kernel runs standalone.</summary>
        public ActRunner Runner { get; }

        /// <summary>本次播放的目标 GameObject。Target GameObject of the playback session.</summary>
        public GameObject Target { get; }

        /// <summary>
        /// 循环播放的第几轮（从 1 起；非循环恒为 1）。一轮在 <c>Duration</c> 处回绕时结束：结束时刻的 Exit 事件仍属于
        /// 该轮，回绕后的 Enter 事件属于下一轮。内核按回绕次数递增，不依赖事件时间回退推测。
        /// 1-based loop round (always 1 for non-looping playback). An Exit at Duration belongs to the ending round;
        /// an Enter after the rewind belongs to the next round.
        /// </summary>
        public int Round { get; }

        /// <summary>创建一个事件上下文。Creates an event context.</summary>
        public ActEventContext(string key, string nodeId, ActEventPhase phase, float time, float localTime,
            ActRunner runner, GameObject target, int round = 1)
        {
            Key = key;
            NodeId = nodeId;
            Phase = phase;
            Time = time;
            LocalTime = localTime;
            Runner = runner;
            Target = target;
            Round = round < 1 ? 1 : round;
        }
    }

    /// <summary>
    /// 内核事件回调：热路径上直接以 <c>in</c> 参数调用，不分配、不装箱。
    /// Kernel-level event callback invoked with an <c>in</c> argument; no allocation or boxing.
    /// </summary>
    /// <param name="context">只读事件上下文。Event context.</param>
    [System.CLSCompliant(false)]
    public delegate void ActEventCallback(in ActEventContext context);
}
