using System;
using System.Collections.Generic;
using System.Globalization;
using PowerCellStudio.Act;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>抽象组件测试类型：不能作为数值属性的目标组件类型（校验报抽象错误，选择器不列出）。</summary>
    public abstract class ActNumericAbstractTestComponent : MonoBehaviour
    {
        public float amount = 1f;
    }

    /// <summary>第二个测试目标组件：用于验证“改组件类型后重列字段”与不兼容字段清理。</summary>
    public class ActNumericOtherTestTarget : MonoBehaviour
    {
        public int otherInt = 4;
        public float otherFloat = 1f;

        [SerializeField] private double _otherHiddenDouble = 2.0;

        public double OtherHiddenDouble => _otherHiddenDouble;
    }

    /// <summary>ActNumericOtherTestTarget 的派生组件：用于验证改组件类型时兼容字段被保留、不兼容字段被清理。</summary>
    public class ActNumericDerivedTestTarget : ActNumericOtherTestTarget
    {
        public float extra = 1f;
    }

    /// <summary>数值属性测试组件的基类：提供一个继承的 public float、一个继承的 [SerializeField] private int。</summary>
    public class ActNumericTestBase : MonoBehaviour
    {
        [SerializeField] private int _inheritedInt = 10;

        public float inheritedPublic = 2.5f;

        public int InheritedInt => _inheritedInt;

        public void SetInheritedInt(int value)
        {
            _inheritedInt = value;
        }
    }

    /// <summary>
    /// 数值属性测试目标组件：覆盖 float / int / double、public 与 [SerializeField] private、继承字段，
    /// 以及必须被排除/报错的 static、readonly、const、string、bool、Vector3、属性与未序列化 private 字段。
    /// </summary>
    public class ActNumericTestTarget : ActNumericTestBase
    {
        public float speed = 1f;
        public int count = 3;
        public double ratio = 0.25;

        [SerializeField] private float _hidden = 5f;
        [SerializeField] private double _hiddenDouble = 0.5;

        public static float StaticValue = 9f;
        public readonly float ReadonlyValue = 7f;
        public const float ConstValue = 8f;

        public string label = "x";
        public bool flag;
        public Vector3 vector;

        private float _privateUnserialized = 4f;

        public float Hidden => _hidden;
        public double HiddenDouble => _hiddenDouble;
        public float PrivateUnserialized => _privateUnserialized;
        public float PropertyValue { get; set; } = 1f;

        public void SetHidden(float value)
        {
            _hidden = value;
        }

        public void SetHiddenDouble(double value)
        {
            _hiddenDouble = value;
        }

        public void ResetValues()
        {
            inheritedPublic = 2.5f;
            SetInheritedInt(10);
            speed = 1f;
            count = 3;
            ratio = 0.25;
            SetHidden(5f);
            SetHiddenDouble(0.5);
        }
    }

    /// <summary>
    /// 测试用观察探针节点：在通道之后注册一个 pass，在每个 OnAfterEvaluate 记录目标字段当前值（含中间边界 flush）。
    /// 仅用于验证“u=1 先结算再退出”与 Keep/Restore 写入时序；会分配字符串，不用于性能基准。
    /// </summary>
    [Serializable]
    public sealed class NumericObserverNode : ActNode
    {
        public string observeField = "speed";
        [NonSerialized] public List<string> Samples = new List<string>();

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            if (context.Playback != null && context.Target != null)
            {
                context.Playback.AddPass(new ObserverPass(context.Playback, context.Target, observeField, Samples));
            }

            return new ObserverRuntime();
        }

        private sealed class ObserverRuntime : ActNodeRuntime
        {
        }

        private sealed class ObserverPass : ActPlaybackPass
        {
            private readonly ActNumericTestTarget _target;
            private readonly string _field;
            private readonly List<string> _samples;

            public ObserverPass(ActPlayback playback, GameObject target, string field, List<string> samples)
            {
                _ = playback ?? throw new ArgumentNullException(nameof(playback));
                _target = target.GetComponent<ActNumericTestTarget>();
                _field = field;
                _samples = samples ?? throw new ArgumentNullException(nameof(samples));
            }

            public override void OnAfterEvaluate(float time)
            {
                if (_target == null || _samples == null)
                {
                    return;
                }

                double value;
                switch (_field)
                {
                    case "count":
                        value = _target.count;
                        break;
                    case "ratio":
                        value = _target.ratio;
                        break;
                    case "Hidden":
                        value = _target.Hidden;
                        break;
                    default:
                        value = _target.speed;
                        break;
                }

                _samples.Add(time.ToString("0.###", CultureInfo.InvariantCulture) + "|" +
                             value.ToString("0.###", CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>
    /// 测试用 Tick 观察探针节点：在自己的 OnTick 里读取目标字段，用于证明数值节点不在各自 OnTick 中写目标，
    /// 目标只在全部节点 Tick 之后由通道一次性写入最终合成值。
    /// </summary>
    [Serializable]
    public sealed class NumericTickProbeNode : ActNode
    {
        public string observeField = "speed";
        [NonSerialized] public List<double> SeenInTick = new List<double>();

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            return new Runtime(context.Target, observeField, SeenInTick);
        }

        private sealed class Runtime : ActNodeRuntime
        {
            private readonly ActNumericTestTarget _target;
            private readonly string _field;
            private readonly List<double> _seen;

            public Runtime(GameObject target, string field, List<double> seen)
            {
                _target = target != null ? target.GetComponent<ActNumericTestTarget>() : null;
                _field = field;
                _seen = seen ?? new List<double>();
            }

            public override void OnTick(float localTime, float deltaTime)
            {
                if (_target == null || _seen == null)
                {
                    return;
                }

                double value;
                switch (_field)
                {
                    case "count":
                        value = _target.count;
                        break;
                    case "ratio":
                        value = _target.ratio;
                        break;
                    case "Hidden":
                        value = _target.Hidden;
                        break;
                    default:
                        value = _target.speed;
                        break;
                }

                _seen.Add(value);
            }
        }
    }

    /// <summary>数值属性性能基准目标：32 个 public float 数值字段，供 1000 活跃节点跨多个通道的真实写入基准使用。</summary>
    public sealed class ActNumericPerfTarget : MonoBehaviour
    {
        public float f0, f1, f2, f3, f4, f5, f6, f7;
        public float f8, f9, f10, f11, f12, f13, f14, f15;
        public float f16, f17, f18, f19, f20, f21, f22, f23;
        public float f24, f25, f26, f27, f28, f29, f30, f31;

        /// <summary>字段名表（下标 0..31）。Field name lookup without reflection.</summary>
        public static readonly string[] FieldNames =
        {
            "f0", "f1", "f2", "f3", "f4", "f5", "f6", "f7",
            "f8", "f9", "f10", "f11", "f12", "f13", "f14", "f15",
            "f16", "f17", "f18", "f19", "f20", "f21", "f22", "f23",
            "f24", "f25", "f26", "f27", "f28", "f29", "f30", "f31"
        };

        public float[] Snapshot()
        {
            return new[]
            {
                f0, f1, f2, f3, f4, f5, f6, f7, f8, f9, f10, f11, f12, f13, f14, f15,
                f16, f17, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27, f28, f29, f30, f31
            };
        }

        public void SetAll(float value)
        {
            f0 = f1 = f2 = f3 = f4 = f5 = f6 = f7 = value;
            f8 = f9 = f10 = f11 = f12 = f13 = f14 = f15 = value;
            f16 = f17 = f18 = f19 = f20 = f21 = f22 = f23 = value;
            f24 = f25 = f26 = f27 = f28 = f29 = f30 = f31 = value;
        }

        public float Get(int index)
        {
            switch (index)
            {
                case 0: return f0; case 1: return f1; case 2: return f2; case 3: return f3;
                case 4: return f4; case 5: return f5; case 6: return f6; case 7: return f7;
                case 8: return f8; case 9: return f9; case 10: return f10; case 11: return f11;
                case 12: return f12; case 13: return f13; case 14: return f14; case 15: return f15;
                case 16: return f16; case 17: return f17; case 18: return f18; case 19: return f19;
                case 20: return f20; case 21: return f21; case 22: return f22; case 23: return f23;
                case 24: return f24; case 25: return f25; case 26: return f26; case 27: return f27;
                case 28: return f28; case 29: return f29; case 30: return f30; default: return f31;
            }
        }
    }
}
