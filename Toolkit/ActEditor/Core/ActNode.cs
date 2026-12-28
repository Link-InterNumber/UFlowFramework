using System;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 时间轴上一条 Act 节点的可序列化数据基类。
    /// Serializable data base for a node on an Act timeline. Concrete node types are stored
    /// polymorphically through <see cref="UnityEngine.SerializeReference"/> and keep their data here.
    /// </summary>
    [Serializable]
    public abstract class ActNode
    {
        /// <summary>节点允许的最短时长（秒）。Minimum allowed node length in seconds.</summary>
        public const float MinLength = 0.01f;

        /// <summary>新建节点的默认时长（秒）。Default length of a newly created node in seconds.</summary>
        public const float DefaultLength = 1f;

        /// <summary>资产内稳定且唯一的 GUID 文本。Stable unique GUID text within the owning Act.</summary>
        public string id = Guid.NewGuid().ToString("N");

        /// <summary>节点开始时间（秒，≥ 0）。Node start time in seconds, must be non-negative.</summary>
        public float start;

        /// <summary>节点时长（秒，≥ <see cref="MinLength"/>）。Node length in seconds.</summary>
        public float length = DefaultLength;

        /// <summary>
        /// 为一次播放/预览会话构造独立的运行时状态；禁止把运行时状态写回节点数据。
        /// 内核对本节点只调用一次工厂，并在会话结束时释放返回的运行时。
        /// Creates fresh per-session state. The kernel calls this once per session and disposes the result.
        /// </summary>
        public abstract ActNodeRuntime CreateRuntime(ActNodeCompileContext context);

        /// <summary>
        /// 可覆写的自定义校验：检查节点数据与（可空的）目标绑定，通过上下文报告 Error/Warning。
        /// 必须只读、不抛出异常、不修改资产；通用结构校验由 <see cref="ActValidator"/> 负责。
        /// Optional read-only validation hook; report problems through <paramref name="context"/>.
        /// </summary>
        public virtual void Validate(ActNodeValidationContext context) { }

        /// <summary>节点的排他结束时间。Exclusive end time of the node.</summary>
        public float End => start + length;

        /// <summary>开始时间与时长是否满足基本范围约束。Whether the time range satisfies the basic constraints.</summary>
        public bool HasValidTimeRange =>
            !float.IsNaN(start) && !float.IsInfinity(start) && start >= 0f &&
            !float.IsNaN(length) && !float.IsInfinity(length) && length >= MinLength;

        /// <summary>为节点分配新的 GUID，用于复制或补全缺失引用。Assigns a fresh GUID for copies or missing references.</summary>
        public void AssignNewId()
        {
            id = Guid.NewGuid().ToString("N");
        }

        /// <summary>缺失 id 时补一个；已有 id 保持不变。Fills a missing id while preserving existing ids.</summary>
        public void EnsureId()
        {
            if (string.IsNullOrEmpty(id))
            {
                AssignNewId();
            }
        }
    }
}
