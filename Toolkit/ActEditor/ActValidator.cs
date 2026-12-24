using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// Act 数据的通用结构与节点自定义校验：缺失引用、重复 id、时间范围、同轨道重叠，并调用
    /// 每个节点的 <see cref="ActNode.Validate"/>。结构/全局问题用 <see cref="ActNodeValidationContext.StructuralError"/>
    /// （Act 范围，阻塞整条播放）；节点自定义 <c>Error</c> 是节点范围，只禁用并跳过该节点；<c>Warning</c> 仅提示。
    /// 只读、不修改资产；不依赖 UI，可供编辑器与后续运行时编译共享。
    /// Generic structural validation plus per-node <see cref="ActNode.Validate"/> hooks. Pure and
    /// read-only; shared by the editor and runtime compilation. Structural errors block playback; node errors skip one node.
    /// </summary>
    public static class ActValidator
    {
        /// <summary>
        /// 校验整份 Act。返回按发现顺序排列的问题；同一节点可报告多条问题。
        /// Validates the asset without modifying it. <paramref name="target"/> may be null.
        /// </summary>
        public static List<ActProblem> Validate(ActAsset asset, GameObject target = null)
        {
            var problems = new List<ActProblem>();
            if (asset == null)
            {
                problems.Add(new ActProblem(ActProblemSeverity.Error, "没有可校验的 Act"));
                return problems;
            }

            if (asset.tracks == null)
            {
                problems.Add(new ActProblem(ActProblemSeverity.Error, "轨道列表丢失"));
                return problems;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            List<TransformClaim> transformClaims = null;
            List<AnimationClaim> animationClaims = null;
            for (var trackIndex = 0; trackIndex < asset.tracks.Count; trackIndex++)
            {
                var track = asset.tracks[trackIndex];
                if (track == null)
                {
                    problems.Add(new ActProblem(ActProblemSeverity.Error, "轨道引用丢失", trackIndex, -1, null));
                    continue;
                }

                if (track.nodes == null)
                {
                    problems.Add(new ActProblem(ActProblemSeverity.Error, "轨道节点列表丢失", trackIndex, -1, null));
                    continue;
                }

                var timedNodes = new List<ActNodeValidationContext>();
                for (var nodeIndex = 0; nodeIndex < track.nodes.Count; nodeIndex++)
                {
                    var node = track.nodes[nodeIndex];
                    var context = new ActNodeValidationContext(target, trackIndex, nodeIndex, node, problems);
                    if (node == null)
                    {
                        context.StructuralError("节点引用或类型丢失");
                        continue;
                    }

                    var id = node.id;
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        context.StructuralError("节点 id 缺失");
                    }
                    else if (!ids.Add(id))
                    {
                        context.StructuralError("节点 id 重复");
                    }

                    if (!node.HasValidTimeRange || float.IsInfinity(node.End) || node.End <= node.start)
                    {
                        context.StructuralError("开始时间或时长无效：开始须 ≥ 0，时长须 ≥ 0.01 秒，结束时间须有限");
                    }
                    else
                    {
                        timedNodes.Add(context);
                    }

                    try
                    {
                        node.Validate(context);
                    }
                    catch (Exception exception)
                    {
                        context.Error(node.GetType().Name + " 校验异常：" + exception.Message);
                    }

                    // Transform 通道占用者：仅合法时间范围且受支持的（空间, 通道）组合参与“同空间同通道重叠”检查；
                    // 非法枚举/不支持的 World+Scale 已由节点 Validate 报错，不再作为通道占用者。
                    if (node is ActTransformNode transformNode && node.HasValidTimeRange && !float.IsInfinity(node.End) &&
                        node.End > node.start &&
                        ActTransformChannels.TryGetChannelIndex(transformNode.channel, transformNode.space, out var transformChannel))
                    {
                        if (transformClaims == null)
                        {
                            transformClaims = new List<TransformClaim>();
                        }

                        transformClaims.Add(new TransformClaim
                        {
                            Node = transformNode,
                            Context = context,
                            Channel = transformChannel
                        });
                    }

                    // 动画片段占用者：同一目标上任意两个动画节点的活动区间不得重叠；只统计时间范围合法的节点。
                    if (node is ActAnimationNode animationNode && node.HasValidTimeRange && !float.IsInfinity(node.End) &&
                        node.End > node.start)
                    {
                        if (animationClaims == null)
                        {
                            animationClaims = new List<AnimationClaim>();
                        }

                        animationClaims.Add(new AnimationClaim
                        {
                            Node = animationNode,
                            Context = context
                        });
                    }
                }

                ReportOverlaps(timedNodes);
            }

            if (transformClaims != null)
            {
                ReportTransformChannelConflicts(transformClaims);
            }

            if (animationClaims != null)
            {
                ReportAnimationConflicts(animationClaims);
            }

            return problems;
        }

        /// <summary>一条 Transform 通道占用声明：节点、其校验上下文与内部通道下标。A Transform channel claim.</summary>
        private struct TransformClaim
        {
            public ActTransformNode Node;
            public ActNodeValidationContext Context;
            public int Channel;
        }

        /// <summary>
        /// 同一 Transform 同一属性（同空间同通道）的活动区间重叠 → 双方都得到带定位的 Error；半开区间 <c>[start, end)</c>
        /// 相交才冲突，端点相邻允许。不同通道/不同空间是独立通道，可并行。
        /// </summary>
        private static void ReportTransformChannelConflicts(List<TransformClaim> claims)
        {
            if (claims.Count < 2)
            {
                return;
            }

            List<TransformClaim>[] byChannel = null;
            for (var i = 0; i < claims.Count; i++)
            {
                var claim = claims[i];
                if (byChannel == null)
                {
                    byChannel = new List<TransformClaim>[ActTransformChannels.ChannelCount];
                }

                var bucket = byChannel[claim.Channel];
                if (bucket == null)
                {
                    bucket = new List<TransformClaim>();
                    byChannel[claim.Channel] = bucket;
                }

                bucket.Add(claim);
            }

            for (var channel = 0; channel < byChannel.Length; channel++)
            {
                var bucket = byChannel[channel];
                if (bucket == null || bucket.Count < 2)
                {
                    continue;
                }

                // 规范顺序：轨道升序 → 节点下标升序（= 校验发现顺序）；逐一检查所有重叠对，双方都报 Error。
                for (var i = 0; i < bucket.Count; i++)
                {
                    var left = bucket[i];
                    for (var j = i + 1; j < bucket.Count; j++)
                    {
                        var right = bucket[j];
                        if (left.Node.start >= right.Node.End || right.Node.start >= left.Node.End)
                        {
                            continue;
                        }

                        left.Context.StructuralError(DescribeTransformConflict(left.Node, right.Node, right.Context));
                        right.Context.StructuralError(DescribeTransformConflict(right.Node, left.Node, left.Context));
                    }
                }
            }
        }

        private static string DescribeTransformConflict(ActTransformNode self, ActTransformNode other,
            ActNodeValidationContext otherContext)
        {
            return "变换通道冲突：与 轨道 " + (otherContext.TrackIndex + 1) + " · 第 " + (otherContext.NodeIndex + 1) +
                   " 个节点（" + self.space + " " + ActTransformChannels.DescribeChannel(self.channel) +
                   "）的活动区间重叠：本节点 [" + FormatTime(self.start) + ", " + FormatTime(self.End) + ") vs 对方 [" +
                   FormatTime(other.start) + ", " + FormatTime(other.End) + ")；同空间同通道的节点区间不得重叠（端点相邻允许）";
        }

        private static string FormatTime(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>一条动画片段占用声明：节点与其校验上下文。An animation-clip claim on the single runner target.</summary>
        private struct AnimationClaim
        {
            public ActAnimationNode Node;
            public ActNodeValidationContext Context;
        }

        /// <summary>
        /// 同一目标上的动画片段节点活动区间重叠 → 双方各得一条带定位的 Error；半开区间 <c>[start, end)</c> 相交才冲突，
        /// 端点相邻允许（先退出旧节点并恢复 Animator，再进入新节点接管）。所有内置节点都作用于 Runner 所在目标，
        /// 因此这里检查全部动画节点对，与 Transform 通道/数值通道互不参与。
        /// </summary>
        private static void ReportAnimationConflicts(List<AnimationClaim> claims)
        {
            if (claims.Count < 2)
            {
                return;
            }

            // claims 按（轨道升序 → 节点下标升序）收集，与校验发现顺序一致；逐一检查所有重叠对，双方都报 Error。
            for (var i = 0; i < claims.Count; i++)
            {
                var left = claims[i];
                for (var j = i + 1; j < claims.Count; j++)
                {
                    var right = claims[j];
                    if (left.Node.start >= right.Node.End || right.Node.start >= left.Node.End)
                    {
                        continue;
                    }

                    left.Context.StructuralError(DescribeAnimationConflict(left.Node, right.Node, right.Context));
                    right.Context.StructuralError(DescribeAnimationConflict(right.Node, left.Node, left.Context));
                }
            }
        }

        private static string DescribeAnimationConflict(ActAnimationNode self, ActAnimationNode other,
            ActNodeValidationContext otherContext)
        {
            return "动画冲突：与 轨道 " + (otherContext.TrackIndex + 1) + " · 第 " + (otherContext.NodeIndex + 1) +
                   " 个节点 的活动区间重叠：本节点 [" + FormatTime(self.start) + ", " + FormatTime(self.End) + ") vs 对方 [" +
                   FormatTime(other.start) + ", " + FormatTime(other.End) + ")；同一目标上的动画片段节点区间不得重叠（端点相邻允许）";
        }

        /// <summary>半开区间 [start, end) 相交即冲突，端点相邻允许；冲突双方都获得定位消息。</summary>
        private static void ReportOverlaps(List<ActNodeValidationContext> timedNodes)
        {
            if (timedNodes.Count < 2)
            {
                return;
            }

            timedNodes.Sort((left, right) =>
            {
                var byStart = left.Node.start.CompareTo(right.Node.start);
                return byStart != 0 ? byStart : left.NodeIndex.CompareTo(right.NodeIndex);
            });

            var longest = timedNodes[0];
            for (var i = 1; i < timedNodes.Count; i++)
            {
                var current = timedNodes[i];
                if (current.Node.start < longest.Node.End)
                {
                    current.StructuralError("与同轨道第 " + (longest.NodeIndex + 1) + " 个节点重叠");
                    longest.StructuralError("与同轨道第 " + (current.NodeIndex + 1) + " 个节点重叠");
                }

                if (current.Node.End > longest.Node.End)
                {
                    longest = current;
                }
            }
        }
    }
}
