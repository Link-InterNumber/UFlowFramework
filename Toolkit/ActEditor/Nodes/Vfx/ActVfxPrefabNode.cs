using System;
using System.Globalization;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 「特效 / 特效 Prefab」内置节点：进入区间 <c>[start, end)</c> 时把
    /// <see cref="AssetPath{GameObject}"/> 指向的 Prefab 实例化到目标处，退出/停止/重播/销毁时销毁该实例；
    /// 实例内全部 <see cref="ParticleSystem"/> 的 <c>main.simulationSpeed</c> 按
    /// <c>speedMultiplier × D / length</c> 设置（D = Prefab 内各粒子系统 <c>main.duration + max(main.startDelay)</c>
    /// 的最大值），因此把节点拉长会让粒子变慢、压短会让粒子变快。
    /// Built-in VFX prefab node; see spec §4/§5.
    /// </summary>
    /// <remarks>
    /// <para><b>资源：</b><see cref="prefab"/> 是 <see cref="AssetPath{GameObject}"/>；会话 Prepare 阶段经借用的
    /// <see cref="IAssetLoader"/> 一次发起全部（不同地址的）加载（同址共享一次加载，由
    /// <see cref="ActResourceLedger{T}"/> 记账），全部就绪后内核才进入 Playing。空路径、非法 speedMultiplier 是校验
    /// Error；加载失败/空资源/加载器异常 → 带节点定位与地址的 Error 并进入 Error（不挂起）。已接受的地址在会话结束时经
    /// <see cref="IAssetLoader.Release(string)"/> 恰好归还一次；取消后迟到的成功/失败回调按 generation 忽略。</para>
    /// <para><b>实例：</b>进入区间时 <c>Object.Instantiate(prefab, target.position, target.rotation, target)</c>：
    /// 父级 = 目标 Transform，世界位置/旋转 = 目标当前位置/旋转（即局部位置 0、局部旋转 identity，缩放沿用 Prefab 根），
    /// 实例名 = <c>Prefab 名 + " (ActVfx " + 节点 id 前 8 位 + ")"</c>，是目标的直接子对象。节点只持有并销毁自己创建的那个
    /// 实例引用（不按名称/层级扫描删除别的对象）；清理同步且幂等，覆盖区间退出、自然播完、Stop、重播清理、异常回滚与
    /// Runner 的 <c>OnDestroy</c>。不会写入 Prefab 资产或目标上的任何组件。</para>
    /// <para><b>时长拉伸：</b>进入以及每次 <c>OnTick</c> 都读取节点**当前**的 <c>length</c> / <c>speedMultiplier</c> 重新计算
    /// 倍率（不缓存旧倍率；变化时写回每个粒子系统的 <c>main.simulationSpeed</c>），D 在每次 Prepare（新会话）按加载到的
    /// Prefab 重新计算并在属性面板按资产实时显示。<see cref="ActRunner.Speed"/> 只缩放时间轴推进，不改变该倍率。</para>
    /// <para><b>EditMode 门控：</b>仅 <c>Application.isPlaying</c> 时实例化/播放；EditMode 下仍参与校验与资源准备，但
    /// <c>OnEnter/OnTick/OnExit</c> 不创建实例、不触碰粒子系统（节点标 <c>PlayModeOnly = true</c>，编辑器时间轴/属性面板
    /// 显示「需 Play 模式预览」）。没有粒子系统的 Prefab 在 Prepare 时给 Warning 并原样实例化（不调整速度）。</para>
    /// </remarks>
    [Serializable]
    [System.CLSCompliant(false)]
    [ActNode("特效", "特效 Prefab",
        Description = "用 AssetPath<GameObject> 经 UFlow IAssetLoader 异步加载特效 Prefab；进入区间时在目标处实例化（父级目标 Transform），退出/停止时销毁实例且不改源 Prefab；按 speedMultiplier × 自然时长 D / 节点时长 length 设置全部 ParticleSystem 的 simulationSpeed（拉长变慢、压短变快）；只校验并标「需 Play 模式预览」，仅 Play 模式执行。",
        Keywords = "vfx, fx, particle, particlesystem, prefab, effect, 特效, 粒子, 预制体, 特效prefab, 播放, 拉伸, 变速, 实例化",
        PlayModeOnly = true)]
    public sealed class ActVfxPrefabNode : ActNode
    {
        private const string EmptyPathMessage = "特效 Prefab 资源路径为空：请在 prefab 中指定 GameObject 预制体资产路径";
        private const string InvalidSpeedMessage = "speedMultiplier 必须为正的有限数值：当前 ";

        // 诊断计数（internal，仅测试与证据断言用）：加载/归还次数、实例创建/销毁/活跃数。
        internal static long DiagnosticLoads;
        internal static long DiagnosticReleases;
        internal static long DiagnosticInstancesCreated;
        internal static long DiagnosticInstancesDestroyed;
        internal static long DiagnosticActiveInstances;

        internal static void ResetDiagnostics()
        {
            DiagnosticLoads = 0;
            DiagnosticReleases = 0;
            DiagnosticInstancesCreated = 0;
            DiagnosticInstancesDestroyed = 0;
            DiagnosticActiveInstances = 0;
        }

        /// <summary>特效 Prefab 资源路径（<c>AssetPath&lt;GameObject&gt;.assetPath</c> 经 UFlow 加载器加载）。Prefab asset path.</summary>
        public AssetPath<GameObject> prefab = new AssetPath<GameObject> { assetPath = string.Empty };

        /// <summary>节点自身的速度倍率，默认 1（须为正的有限数值，否则校验 Error）。Node speed multiplier; default 1.</summary>
        public float speedMultiplier = 1f;

        /// <summary>
        /// 当前有效粒子倍率 = <c>speedMultiplier × naturalDuration / length</c>（任一参数非正/非有限时为 0）。
        /// 与 04 的 <see cref="ActNodeCompileContext.GetPlaybackRate"/> 使用同一公式；每次调用读取当前 <c>length</c>，
        /// 不缓存旧倍率。Effective simulationSpeed for the given prefab natural duration; zero for invalid input.
        /// </summary>
        /// <param name="naturalDuration">Prefab 自然时长 D（秒，见 <see cref="ActVfxDuration"/>）。Natural duration in seconds.</param>
        public float GetPlaybackRate(float naturalDuration)
        {
            return ActNodeCompileContext.ComputePlaybackRate(naturalDuration, length, speedMultiplier);
        }

        /// <summary>
        /// 校验：prefab 空路径 → Error；speedMultiplier 非正/非有限 → Error。没有粒子系统不是结构错误：
        /// Prepare 加载到 Prefab 后给 Warning 并原样实例化；缺 AudioSource 之类的目标组件也不适用于本节点。
        /// </summary>
        public override void Validate(ActNodeValidationContext context)
        {
            if (prefab == null || string.IsNullOrWhiteSpace(prefab.assetPath))
            {
                context.Error(EmptyPathMessage);
            }

            if (!(speedMultiplier > 0f) || float.IsInfinity(speedMultiplier))
            {
                context.Error(InvalidSpeedMessage + speedMultiplier.ToString(CultureInfo.InvariantCulture));
            }
        }

        /// <summary>
        /// 为一次会话创建独立的特效运行时：向会话级 <see cref="ActResourceLedger{T}"/> 登记 prefab 地址（同地址共享一次加载）；
        /// 不修改节点数据。编译期错误（无目标/无会话/空路径/非法 speedMultiplier/无加载器）通过
        /// <see cref="ActNodeCompileContext.Error"/> 报告并返回惰性运行时。
        /// </summary>
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            if (context == null)
            {
                return new InactiveRuntime();
            }

            // 仅 EditMode 确定性预览：只校验、不加载 prefab、不实例化。真实实例化/粒子只在 Play 模式预览与运行时。
            if (context.IsEditModePreview)
            {
                return new InactiveRuntime();
            }

            if (context.Target == null)
            {
                context.Error("没有目标 GameObject（无法实例化特效 Prefab）");
                return new InactiveRuntime();
            }

            var node = context.Node as ActVfxPrefabNode;
            if (node == null || context.Playback == null)
            {
                context.Error("没有播放会话（无法实例化特效 Prefab）");
                return new InactiveRuntime();
            }

            var rawAddress = node.prefab == null ? null : node.prefab.assetPath;
            if (string.IsNullOrWhiteSpace(rawAddress))
            {
                context.Error(EmptyPathMessage);
                return new InactiveRuntime();
            }

            if (!(node.speedMultiplier > 0f) || float.IsInfinity(node.speedMultiplier))
            {
                context.Error(InvalidSpeedMessage + node.speedMultiplier.ToString(CultureInfo.InvariantCulture));
                return new InactiveRuntime();
            }

            if (context.Loader == null)
            {
                context.Error("没有可用的资源加载器：特效 Prefab 节点需要通过 IAssetLoader 准备 prefab");
                return new InactiveRuntime();
            }

            var ledger = context.Playback.FindPass<ActResourceLedger<GameObject>>();
            if (ledger == null)
            {
                ledger = new ActResourceLedger<GameObject>(context.Loader,
                    () => DiagnosticLoads++,
                    () => DiagnosticReleases++);
                context.Playback.AddPass(ledger);
            }

            var address = rawAddress.Trim();
            var slot = ledger.Acquire(address);
            var targetTransform = context.Target.transform;
            return new VfxRuntime(context, node, targetTransform, ledger, slot, address);
        }

        private sealed class InactiveRuntime : ActNodeRuntime
        {
        }

        /// <summary>
        /// 单个特效节点的运行时状态：Prepare 等待账本并一次性缓存 Prefab 与 D；OnEnter 在 Play 模式实例化并缓存
        /// <see cref="ParticleSystem"/>[]；OnTick 只在 live 倍率变化时写回 simulationSpeed（零分配）；OnExit/Dispose 同步销毁实例。
        /// </summary>
        private sealed class VfxRuntime : ActNodeRuntime
        {
            private ActNodeCompileContext _context;
            private ActVfxPrefabNode _node;
            private Transform _target;
            private readonly ActResourceLedger<GameObject> _ledger;
            private readonly int _slot;
            private readonly string _address;

            private GameObject _prefab;
            private GameObject _instance;
            private ParticleSystem[] _particles;
            private float _naturalDuration;
            private float _lastAppliedRate = float.NaN;
            private bool _entered;
            private bool _hasInstance;
            private bool _disposed;

            public VfxRuntime(ActNodeCompileContext context, ActVfxPrefabNode node, Transform target,
                ActResourceLedger<GameObject> ledger, int slot, string address)
            {
                _context = context;
                _node = node;
                _target = target;
                _ledger = ledger;
                _slot = slot;
                _address = address;
            }

            public override void Prepare(Action<bool> complete)
            {
                if (_disposed)
                {
                    complete?.Invoke(false);
                    return;
                }

                _ledger.Prepare(_slot, (ok, detail) => OnLedgerSettled(ok, detail, complete));
            }

            private void OnLedgerSettled(bool ok, string detail, Action<bool> complete)
            {
                if (_disposed)
                {
                    return;
                }

                if (!ok)
                {
                    _context?.Error("特效 Prefab 加载失败：无法加载 GameObject '" + _address + "'（" +
                                    (string.IsNullOrEmpty(detail) ? "加载失败回调" : detail) + "）");
                    complete?.Invoke(false);
                    return;
                }

                var prefab = _ledger.GetAsset(_slot);
                if (prefab == null)
                {
                    _context?.Error("特效 Prefab 加载失败：无法加载 GameObject '" + _address + "'（加载器返回了空资源）");
                    complete?.Invoke(false);
                    return;
                }

                _prefab = prefab;
                _naturalDuration = ActVfxDuration.ComputeNaturalDuration(prefab, out var particleCount);
                if (particleCount == 0)
                {
                    _context?.Warning("特效 Prefab 内没有 ParticleSystem：将原样实例化，不调整播放速度（" + _address + "）");
                }
                else if (!(_naturalDuration > 0f) || float.IsInfinity(_naturalDuration))
                {
                    _context?.Warning("特效 Prefab 的粒子自然时长为 0：simulationSpeed 将为 0（" + _address + "）");
                }

                complete?.Invoke(true);
            }

            public override void OnEnter(float localTime)
            {
                if (_disposed || _entered)
                {
                    return;
                }

                // EditMode 只校验/准备，绝不实例化或播放：真实运行只在 Play 模式发生。
                if (!Application.isPlaying)
                {
                    return;
                }

                if (_prefab == null)
                {
                    throw new InvalidOperationException("特效 Prefab 尚未就绪：不能进入特效区间（" + _address + "）");
                }

                if (_target == null)
                {
                    throw new InvalidOperationException("特效目标已销毁：无法实例化特效 Prefab（" + _address + "）");
                }

                GameObject instance = null;
                try
                {
                    instance = UnityEngine.Object.Instantiate(_prefab, _target.position, _target.rotation, _target);
                    if (instance == null)
                    {
                        throw new InvalidOperationException("Instantiate 返回了 null");
                    }

                    instance.name = _prefab.name + " (ActVfx " + ShortId(_node == null ? null : _node.id) + ")";
                    _particles = instance.GetComponentsInChildren<ParticleSystem>(true);
                }
                catch (Exception exception)
                {
                    if (instance != null)
                    {
                        DestroyObject(instance);
                    }

                    _particles = null;
                    throw new InvalidOperationException("实例化特效 Prefab 失败：" + exception.Message, exception);
                }

                _instance = instance;
                _hasInstance = true;
                _entered = true;
                _lastAppliedRate = float.NaN;
                ApplyLiveRate(true);
                DiagnosticInstancesCreated++;
                DiagnosticActiveInstances++;
            }

            public override void OnTick(float localTime, float deltaTime)
            {
                if (!_entered || _disposed || !_hasInstance)
                {
                    return;
                }

                // 每次求值都读取 live 的 length / speedMultiplier；只有倍率变化才写回粒子系统（零分配）。
                ApplyLiveRate(false);
                
                var particles = _particles;
                for (var i = 0; i < particles.Length; i++)
                {
                    var particle = particles[i];
                    particle.Simulate(deltaTime, false, false);
                }
            }

            public override void OnExit(float localTime)
            {
                CleanupInstance();
            }

            public override void OnRoundReset()
            {
                // 内核在回绕/重建前已先静默 OnExit；这里只做幂等兜底。
                CleanupInstance();
            }

            public override void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                CleanupInstance();
                _context = null;
                _node = null;
                _target = null;
                _prefab = null;
            }

            private void ApplyLiveRate(bool force)
            {
                var particles = _particles;
                if (particles == null || particles.Length == 0)
                {
                    return;
                }

                var node = _node;
                var rate = node == null
                    ? 0f
                    : ActNodeCompileContext.ComputePlaybackRate(_naturalDuration, node.length, node.speedMultiplier);
                if (!force && rate == _lastAppliedRate)
                {
                    return;
                }

                _lastAppliedRate = rate;
                for (var i = 0; i < particles.Length; i++)
                {
                    var particleSystem = particles[i];
                    if (particleSystem == null)
                    {
                        continue;
                    }

                    // MainModule 是结构体包装：先取出到局部变量，再写 simulationSpeed（写回由结构体内部的 native 引用完成）。
                    var main = particleSystem.main;
                    main.simulationSpeed = rate;
                }
            }

            private void CleanupInstance()
            {
                _entered = false;
                _lastAppliedRate = float.NaN;
                _particles = null;
                if (!_hasInstance)
                {
                    return;
                }

                _hasInstance = false;
                var instance = _instance;
                _instance = null;
                if (instance != null)
                {
                    DestroyObject(instance);
                }

                DiagnosticInstancesDestroyed++;
                DiagnosticActiveInstances--;
            }
        }

        private static string ShortId(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return "node";
            }

            return id.Length <= 8 ? id : id.Substring(0, 8);
        }

        /// <summary>
        /// 同步销毁自己创建的运行时对象（不触碰资产）：退出/Stop 当帧即不残留实例；仅销毁本节点持有的引用。
        /// </summary>
        private static void DestroyObject(UnityEngine.Object target)
        {
            if (target == null)
            {
                return;
            }

            UnityEngine.Object.DestroyImmediate(target);
        }
    }
}
