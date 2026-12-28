using System;
using System.Collections.Generic;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>校验问题的严重程度。Error 是否阻塞整条播放还取决于 <see cref="ActProblem.Scope"/>（仅 Act 范围阻塞）；Warning 仅提示。</summary>
    public enum ActProblemSeverity
    {
        Warning,
        Error
    }

    /// <summary>
    /// 问题的作用范围。<c>Node</c>：节点自身的配置/绑定/资源/运行时错误，只禁用并跳过该节点，
    /// 其余节点照常预览与播放；<c>Act</c>：整条 Act 的结构或全局错误（非法时长、同轨道重叠、
    /// 动画/变换通道冲突、重复 id 等），阻塞整条预览与播放。
    /// </summary>
    public enum ActProblemScope
    {
        Node,
        Act
    }

    /// <summary>
    /// 带轨道/节点定位信息的校验问题，由节点 <c>Validate</c> 或通用校验器写入。
    /// Located validation problem. Track and node indices are zero-based and also identify missing entries.
    /// </summary>
    public readonly struct ActProblem
    {
        /// <summary>严重程度。Severity of the problem.</summary>
        public ActProblemSeverity Severity { get; }

        /// <summary>面向作者的中文说明（含定位信息时由界面拼接位置）。Author-facing message.</summary>
        public string Message { get; }

        /// <summary>所属轨道下标；与轨道无关时为 -1。Zero-based track index, or -1 when not track-specific.</summary>
        public int TrackIndex { get; }

        /// <summary>轨道内节点下标；整条轨道的问题为 -1。Zero-based node index, or -1 for a track-level problem.</summary>
        public int NodeIndex { get; }

        /// <summary>节点 id；节点为空或缺失时为 null。Node id, or null when the node is missing.</summary>
        public string NodeId { get; }

        /// <summary>问题的作用范围：节点局部（只跳过该节点）或整条 Act（阻塞播放）。Scope of the problem.</summary>
        public ActProblemScope Scope { get; }

        /// <summary>是否为阻塞性错误。Whether this problem blocks playback.</summary>
        public bool IsError => Severity == ActProblemSeverity.Error;

        /// <summary>
        /// 是否为阻塞整条 Act 预览/播放的 Error（仅 Act 范围的 Error）。节点局部 Error 只会禁用该节点，
        /// 其余节点继续预览与播放。
        /// </summary>
        public bool BlocksPlayback => Severity == ActProblemSeverity.Error && Scope == ActProblemScope.Act;

        /// <summary>创建一条定位到轨道/节点的问题。Creates a located problem.</summary>
        public ActProblem(ActProblemSeverity severity, string message, int trackIndex = -1, int nodeIndex = -1,
            string nodeId = null, ActProblemScope scope = ActProblemScope.Act)
        {
            Severity = severity;
            Message = message ?? string.Empty;
            TrackIndex = trackIndex;
            NodeIndex = nodeIndex;
            NodeId = nodeId;
            Scope = scope;
        }
    }

    /// <summary>
    /// 节点 <c>Validate</c> 的只读上下文：节点可检查自身数据与（可空的）目标对象，并通过
    /// <see cref="Error"/> / <see cref="Warning"/> 报告问题。调用方持有问题列表，上下文不修改资产。
    /// Validation context passed to <see cref="ActNode.Validate"/>. The caller owns the sink; the context
    /// never mutates the asset. Target is null when validating without a preview target.
    /// </summary>
    public sealed class ActNodeValidationContext
    {
        private readonly ICollection<ActProblem> _problems;

        /// <summary>校验所针对的目标对象；未选择目标时为 null。Target GameObject, or null when unavailable.</summary>
        public GameObject Target { get; }

        /// <summary>节点所属轨道下标。Zero-based track index.</summary>
        public int TrackIndex { get; }

        /// <summary>节点在轨道中的下标。Zero-based node index.</summary>
        public int NodeIndex { get; }

        /// <summary>正在校验的节点；仅在空引用占位时为 null。The node being validated.</summary>
        public ActNode Node { get; }

        /// <summary>
        /// 本次校验/编译是否属于「仅 EditMode 确定性预览」会话（仅 Play 模式执行的节点据此跳过资源准备与运行时）。
        /// Whether the session is an EditMode-only deterministic preview.
        /// </summary>
        public bool IsEditModePreview { get; }

        /// <summary>创建校验上下文。问题写入 <paramref name="problems"/>，调用方负责持有与清理。</summary>
        public ActNodeValidationContext(GameObject target, int trackIndex, int nodeIndex, ActNode node,
            ICollection<ActProblem> problems, bool editModePreview = false)
        {
            Target = target;
            TrackIndex = trackIndex;
            NodeIndex = nodeIndex;
            Node = node;
            IsEditModePreview = editModePreview;
            _problems = problems ?? throw new ArgumentNullException(nameof(problems));
        }

        /// <summary>
        /// 报告节点局部的 Error（例如非法字段、缺失资源路径、目标缺少组件）：只禁用并跳过该节点，
        /// 其余节点照常预览与播放。<see cref="StructuralError"/> 用于阻塞整条 Act 的结构错误。
        /// </summary>
        public void Error(string message) => Report(ActProblemSeverity.Error, message, ActProblemScope.Node);

        /// <summary>报告阻塞整条 Act 的结构性 Error（同轨道重叠、变换/动画通道冲突等）。</summary>
        public void StructuralError(string message) => Report(ActProblemSeverity.Error, message, ActProblemScope.Act);

        /// <summary>报告非阻塞警告。Report a non-blocking warning.</summary>
        public void Warning(string message) => Report(ActProblemSeverity.Warning, message, ActProblemScope.Node);

        private void Report(ActProblemSeverity severity, string message, ActProblemScope scope)
        {
            _problems.Add(new ActProblem(severity, message, TrackIndex, NodeIndex, Node?.id, scope));
        }
    }
}
