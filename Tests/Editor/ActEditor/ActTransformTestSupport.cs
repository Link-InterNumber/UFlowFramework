using System;
using System.Collections.Generic;
using System.Globalization;
using PowerCellStudio.Act;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>变换观察通道名（与 Transform 上可读写的通道一一对应）。Observed Transform channel names.</summary>
    public static class TransformObserveKind
    {
        public const string LocalPosition = "localPosition";
        public const string WorldPosition = "position";
        public const string LocalEuler = "localEulerAngles";
        public const string WorldEuler = "eulerAngles";
        public const string LocalScale = "localScale";

        public static bool IsValid(string value)
        {
            return value == LocalPosition || value == WorldPosition || value == LocalEuler || value == WorldEuler ||
                   value == LocalScale;
        }
    }

    /// <summary>
    /// 变换观察探针节点（测试专用，不带 [ActNode]，不进节点库）：在自己的运行时中向会话注册一个位于
    /// 变换通道之后的 <see cref="TransformObserverPass"/>，在每个 <c>OnAfterEvaluate</c> 记录目标 Transform
    /// 当前通道值（含中间边界 flush），用于验证“先按 u=1 结算终值、再退出”的写入顺序。
    /// 会分配字符串，仅用于语义测试，不用于零分配基准。
    /// </summary>
    [Serializable]
    public sealed class TransformObserverNode : ActNode
    {
        public string observe = TransformObserveKind.LocalPosition;
        [NonSerialized] public List<string> Samples = new List<string>();

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            if (context != null && context.Playback != null && context.Target != null)
            {
                context.Playback.AddPass(new TransformObserverPass(context.Target.transform, observe, Samples));
            }

            return new ObserverRuntime();
        }

        public override void Validate(ActNodeValidationContext context)
        {
            if (!TransformObserveKind.IsValid(observe))
            {
                context.Error("变换观察通道无效：" + observe);
            }
        }

        private sealed class ObserverRuntime : ActNodeRuntime
        {
        }
    }

    /// <summary>注册在变换通道之后的观察 pass：每个求值结束读取一次目标 Transform 的指定通道并记录样本。</summary>
    internal sealed class TransformObserverPass : ActPlaybackPass
    {
        private readonly Transform _target;
        private readonly string _observe;
        private readonly List<string> _samples;

        public TransformObserverPass(Transform target, string observe, List<string> samples)
        {
            _target = target;
            _observe = observe ?? TransformObserveKind.LocalPosition;
            _samples = samples ?? new List<string>();
        }

        public override void OnAfterEvaluate(float time)
        {
            if (_target == null || _samples == null)
            {
                return;
            }

            Vector3 value;
            switch (_observe)
            {
                case TransformObserveKind.WorldPosition:
                    value = _target.position;
                    break;
                case TransformObserveKind.LocalEuler:
                    value = _target.localEulerAngles;
                    break;
                case TransformObserveKind.WorldEuler:
                    value = _target.eulerAngles;
                    break;
                case TransformObserveKind.LocalScale:
                    value = _target.localScale;
                    break;
                default:
                    value = _target.localPosition;
                    break;
            }

            _samples.Add(time.ToString("0.###", CultureInfo.InvariantCulture) + "|" +
                         value.x.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                         value.y.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                         value.z.ToString("0.###", CultureInfo.InvariantCulture));
        }
    }
}
