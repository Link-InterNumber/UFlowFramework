using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 「音频 / 音效」内置节点：进入区间 <c>[start, end)</c> 时把
    /// <see cref="AssetPath{AudioClip}"/> 指向的音频片段在目标处播放（<see cref="volume"/> 0..1、<see cref="loop"/>），
    /// 退出/停止/重播/销毁时停止并清理，不残留声音与 AudioSource；不做时长拉伸、不改变音调（pitch 固定 1）。
    /// Built-in audio clip node; see spec §4/§5.
    /// </summary>
    /// <remarks>
    /// <para><b>资源：</b><see cref="clip"/> 是 <see cref="AssetPath{AudioClip}"/>；会话 Prepare 阶段经借用的
    /// <see cref="IAssetLoader"/> 一次发起全部（不同地址的）加载（同址共享一次加载，由
    /// <see cref="ActResourceLedger{T}"/> 记账），全部就绪后内核才进入 Playing。空路径、NaN volume 是校验 Error；有限但越界
    /// 的 volume 是 Warning 并在播放时钳制到 [0, 1]；加载失败/空资源/加载器异常 → 带节点定位与地址的 Error 并进入
    /// Error（不挂起）。已接受的地址在会话结束时经 <see cref="IAssetLoader.Release(string)"/> 恰好归还一次；取消后迟到的
    /// 成功/失败回调按 generation 忽略。</para>
    /// <para><b>播放器：</b>目标上已有空闲的 <see cref="AudioSource"/>（未在播放且未被本轮会话其它音效节点占用，由
    /// <see cref="ActAudioSourceArbiter"/> 仲裁）时借用它：进入前记录其 clip/volume/loop/pitch/playOnAwake/time，退出时
    /// <c>Stop()</c> 并恢复原状态，不修改用户的长期配置；目标没有 AudioSource 时动态在目标上挂一个专用 AudioSource，
    /// 退出时立即销毁（不泄漏组件）；目标已有 AudioSource 但正在播放（用户音乐或同会话另一个音效节点占用）时，创建一个
    /// 名为 <c>ActAudio_&lt;节点 id 前 8 位&gt;</c> 的专用子播放器，退出时销毁该子对象。因此多个音效节点可叠加播放且互不
    /// 覆盖，也不会打断目标上原有的声音。清理同步且幂等，覆盖区间退出、自然播完、Stop、重播清理、异常回滚与 Runner 的
    /// <c>OnDestroy</c>。</para>
    /// <para><b>时长：</b>音效不参与时长拉伸：不读写 <c>AudioSource.pitch</c> 做拉伸，<c>length</c> 只决定节点区间；
    /// <c>clip.length</c> 自然时长仅用于显示。自然播完（非 loop）与节点退出都以 <c>Stop()</c> 清理为准。</para>
    /// <para><b>EditMode 门控：</b>仅 <c>Application.isPlaying</c> 时播放；EditMode 下仍参与校验与资源准备，但
    /// <c>OnEnter/OnTick/OnExit</c> 不创建 AudioSource、不播放（节点标 <c>PlayModeOnly = true</c>，编辑器时间轴/属性面板
    /// 显示「需 Play 模式预览」）。</para>
    /// </remarks>
    [Serializable]
    [System.CLSCompliant(false)]
    [ActNode("音频", "音效",
        Description = "用 AssetPath<AudioClip> 经 UFlow IAssetLoader 异步加载音频片段；进入区间时在目标处播放（volume 0..1、loop），退出/Stop 停止并清理（不残留声音/不泄漏 AudioSource）；不做时长拉伸、不变调（pitch 固定 1），自然时长仅用于显示；只校验并标「需 Play 模式预览」，仅 Play 模式执行。",
        Keywords = "audio, audioclip, sound, sfx, bgm, music, clip, 音频, 音效, 声音, 播放, 循环, 音量, 音乐",
        PlayModeOnly = true)]
    public sealed class ActAudioNode : ActNode
    {
        private const string EmptyPathMessage = "音效资源路径为空：请在 clip 中指定 AudioClip 资产路径";

        // 诊断计数（internal，仅测试与证据断言用）：加载/归还次数、播放开始/停止次数、活跃播放与专用 AudioSource 数。
        internal static long DiagnosticLoads;
        internal static long DiagnosticReleases;
        internal static long DiagnosticPlaysStarted;
        internal static long DiagnosticPlaysStopped;
        internal static long DiagnosticActivePlaybacks;
        internal static long DiagnosticActiveDedicatedSources;

        internal static void ResetDiagnostics()
        {
            DiagnosticLoads = 0;
            DiagnosticReleases = 0;
            DiagnosticPlaysStarted = 0;
            DiagnosticPlaysStopped = 0;
            DiagnosticActivePlaybacks = 0;
            DiagnosticActiveDedicatedSources = 0;
        }

        /// <summary>音效资源路径（<c>AssetPath&lt;AudioClip&gt;.assetPath</c> 经 UFlow 加载器加载）。Clip asset path.</summary>
        public AssetPath<AudioClip> clip = new AssetPath<AudioClip> { assetPath = string.Empty };

        /// <summary>播放音量（0..1，默认 1）；有限越界值校验 Warning 并在播放时钳制到 [0, 1]，NaN 校验 Error。</summary>
        public float volume = 1f;

        /// <summary>是否循环播放（交给 <c>AudioSource.loop</c>；退出/停止时仍会停止）。Whether the clip loops while active.</summary>
        public bool loop;

        /// <summary>
        /// 把 volume 钳制到 [0, 1]：NaN 与负值 → 0，+∞ / 大于 1 → 1。运行期播放使用该值，永不把越界值写给 AudioSource。
        /// Clamps a volume to [0, 1]; NaN and non-positive values become 0.
        /// </summary>
        public static float ClampVolume(float value)
        {
            if (float.IsNaN(value) || value <= 0f)
            {
                return 0f;
            }

            return value >= 1f ? 1f : value;
        }

        /// <summary>
        /// 校验：clip 空路径 → Error；volume 为 NaN → Error；volume 有限但越界 → Warning（播放时钳制到 [0, 1]）。
        /// 缺 AudioSource 不是错误（运行时会动态挂专用播放器）；资源是否存在在加载阶段判定。
        /// </summary>
        public override void Validate(ActNodeValidationContext context)
        {
            if (clip == null || string.IsNullOrWhiteSpace(clip.assetPath))
            {
                context.Error(EmptyPathMessage);
            }

            if (float.IsNaN(volume))
            {
                context.Error("volume 必须为数值：当前为 NaN");
            }
            else if (volume < 0f || volume > 1f)
            {
                context.Warning("volume 超出 0..1：当前 " + volume.ToString(CultureInfo.InvariantCulture) +
                                "；播放时将钳制到 [0, 1]");
            }
        }

        /// <summary>
        /// 为一次会话创建独立的音效运行时：向会话级 <see cref="ActResourceLedger{T}"/> 登记 clip 地址（同地址共享一次加载），
        /// 并取/登记会话级 <see cref="ActAudioSourceArbiter"/>；不修改节点数据。编译期错误（无目标/无会话/空路径/NaN volume/
        /// 无加载器）通过 <see cref="ActNodeCompileContext.Error"/> 报告并返回惰性运行时。
        /// </summary>
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            if (context == null)
            {
                return new InactiveRuntime();
            }

            // 仅 EditMode 确定性预览：只校验、不加载资源、不播放。真实加载/播放只发生在 Play 模式预览与运行时。
            if (context.IsEditModePreview)
            {
                return new InactiveRuntime();
            }

            if (context.Target == null)
            {
                context.Error("没有目标 GameObject（无法播放音效）");
                return new InactiveRuntime();
            }

            var node = context.Node as ActAudioNode;
            if (node == null || context.Playback == null)
            {
                context.Error("没有播放会话（无法播放音效）");
                return new InactiveRuntime();
            }

            var rawAddress = node.clip == null ? null : node.clip.assetPath;
            if (string.IsNullOrWhiteSpace(rawAddress))
            {
                context.Error(EmptyPathMessage);
                return new InactiveRuntime();
            }

            if (float.IsNaN(node.volume))
            {
                context.Error("volume 必须为数值：当前为 NaN");
                return new InactiveRuntime();
            }

            if (context.Loader == null)
            {
                context.Error("没有可用的资源加载器：音效节点需要通过 IAssetLoader 准备 AudioClip");
                return new InactiveRuntime();
            }

            var ledger = context.Playback.FindPass<ActResourceLedger<AudioClip>>();
            if (ledger == null)
            {
                ledger = new ActResourceLedger<AudioClip>(context.Loader,
                    () => DiagnosticLoads++,
                    () => DiagnosticReleases++);
                context.Playback.AddPass(ledger);
            }

            var arbiter = context.Playback.FindPass<ActAudioSourceArbiter>();
            if (arbiter == null)
            {
                arbiter = new ActAudioSourceArbiter();
                context.Playback.AddPass(arbiter);
            }

            var address = rawAddress.Trim();
            var slot = ledger.Acquire(address);
            return new AudioRuntime(context, node, context.Target, ledger, slot, arbiter, address);
        }

        private sealed class InactiveRuntime : ActNodeRuntime
        {
        }

        /// <summary>
        /// 单个音效节点的运行时状态：Prepare 等待账本；OnEnter 选/建播放器并开始播放（pitch=1、volume 钳制）；
        /// OnTick 不做事（稳态零分配）；OnExit/Dispose 停止并清理、恢复借用播放器状态。
        /// </summary>
        private sealed class AudioRuntime : ActNodeRuntime
        {
            private ActNodeCompileContext _context;
            private ActAudioNode _node;
            private GameObject _target;
            private readonly ActResourceLedger<AudioClip> _ledger;
            private readonly int _slot;
            private readonly ActAudioSourceArbiter _arbiter;
            private readonly string _address;

            private AudioClip _clip;
            private AudioSource _source;
            private GameObject _sourceOwner;
            private bool _usingExistingSource;
            private bool _stateCaptured;
            private bool _hasSource;
            private bool _entered;
            private bool _disposed;

            private AudioClip _originalClip;
            private float _originalVolume;
            private bool _originalLoop;
            private float _originalPitch;
            private bool _originalPlayOnAwake;
            private float _originalTime;

            public AudioRuntime(ActNodeCompileContext context, ActAudioNode node, GameObject target,
                ActResourceLedger<AudioClip> ledger, int slot, ActAudioSourceArbiter arbiter, string address)
            {
                _context = context;
                _node = node;
                _target = target;
                _ledger = ledger;
                _slot = slot;
                _arbiter = arbiter;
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
                    _context?.Error("音效加载失败：无法加载 AudioClip '" + _address + "'（" +
                                    (string.IsNullOrEmpty(detail) ? "加载失败回调" : detail) + "）");
                    complete?.Invoke(false);
                    return;
                }

                var clip = _ledger.GetAsset(_slot);
                if (clip == null)
                {
                    _context?.Error("音效加载失败：无法加载 AudioClip '" + _address + "'（加载器返回了空资源）");
                    complete?.Invoke(false);
                    return;
                }

                _clip = clip;
                complete?.Invoke(true);
            }

            public override void OnEnter(float localTime)
            {
                if (_disposed || _entered)
                {
                    return;
                }

                // EditMode 只校验/准备，绝不创建 AudioSource 或播放：真实播放只在 Play 模式发生。
                if (!Application.isPlaying)
                {
                    return;
                }

                var clip = _clip;
                if (clip == null)
                {
                    throw new InvalidOperationException("音效尚未就绪：不能进入音效区间（" + _address + "）");
                }

                var target = _target;
                if (target == null)
                {
                    throw new InvalidOperationException("音效目标已销毁：无法播放音效（" + _address + "）");
                }

                var volume = ClampVolume(_node == null ? 0f : _node.volume);
                var loop = _node != null && _node.loop;
                AudioSource source = null;
                var dedicated = false;
                try
                {
                    // 1) 目标上已有空闲 AudioSource 且本轮会话尚未被占用 → 借用并记录原状态（退出恢复）。
                    source = _arbiter.TryClaimExisting(target);
                    if (source != null)
                    {
                        CaptureExistingState(source);
                        _usingExistingSource = true;
                    }
                    else
                    {
                        // 2) 目标没有 AudioSource → 在目标上动态挂一个专用播放器（退出销毁组件）。
                        // 3) 目标已有 AudioSource 但正在播放/已被占用 → 子对象上的专用播放器（不打断现有声音、不覆盖同会话叠加音效）。
                        var existingOnTarget = target.GetComponent<AudioSource>();
                        if (existingOnTarget == null)
                        {
                            source = target.AddComponent<AudioSource>();
                        }
                        else
                        {
                            _sourceOwner = new GameObject("ActAudio_" + ShortId(_node == null ? null : _node.id));
                            _sourceOwner.transform.SetParent(target.transform, false);
                            source = _sourceOwner.AddComponent<AudioSource>();
                        }

                        dedicated = true;
                    }

                    source.Stop();
                    source.playOnAwake = false;
                    source.clip = clip;
                    source.volume = volume;
                    source.loop = loop;
                    source.pitch = 1f;
                    source.Play();
                }
                catch (Exception exception)
                {
                    // 回滚部分初始化：销毁新建的专用播放器 / 恢复借用的现有播放器，再交给内核记录定位 Error。
                    if (dedicated)
                    {
                        if (_sourceOwner != null)
                        {
                            DestroyObject(_sourceOwner);
                            _sourceOwner = null;
                        }
                        else if (source != null)
                        {
                            DestroyObject(source);
                        }
                    }
                    else if (source != null)
                    {
                        try
                        {
                            RestoreExistingState(source);
                        }
                        catch (Exception)
                        {
                            // 回滚恢复失败不掩盖原始播放异常；原始异常随 InvalidOperationException 抛出。
                        }
                    }

                    _arbiter.ReleaseClaim(source);
                    _usingExistingSource = false;
                    throw new InvalidOperationException("播放音效失败：" + exception.Message, exception);
                }

                _source = source;
                _hasSource = true;
                _entered = true;
                DiagnosticPlaysStarted++;
                DiagnosticActivePlaybacks++;
                if (dedicated)
                {
                    DiagnosticActiveDedicatedSources++;
                }
            }

            public override void OnTick(float localTime, float deltaTime)
            {
                // 音效不做时长拉伸、不改变 pitch；稳态 Tick 零工作、零分配。
            }

            public override void OnExit(float localTime)
            {
                CleanupSource();
            }

            public override void OnRoundReset()
            {
                // 内核在回绕/重建前已先静默 OnExit；这里只做幂等兜底。
                CleanupSource();
            }

            public override void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                CleanupSource();
                _context = null;
                _node = null;
                _target = null;
                _clip = null;
            }

            private void CaptureExistingState(AudioSource source)
            {
                _originalClip = source.clip;
                _originalVolume = source.volume;
                _originalLoop = source.loop;
                _originalPitch = source.pitch;
                _originalPlayOnAwake = source.playOnAwake;
                _originalTime = _originalClip != null ? source.time : 0f;
                _stateCaptured = true;
            }

            private void RestoreExistingState(AudioSource source)
            {
                if (!_stateCaptured)
                {
                    return;
                }

                var originalClip = _originalClip;
                source.Stop();
                source.clip = originalClip;
                source.volume = _originalVolume;
                source.loop = _originalLoop;
                source.pitch = _originalPitch;
                source.playOnAwake = _originalPlayOnAwake;
                if (originalClip != null)
                {
                    source.time = _originalTime;
                }

                _stateCaptured = false;
                _originalClip = null;
            }

            private void CleanupSource()
            {
                _entered = false;
                if (!_hasSource)
                {
                    return;
                }

                _hasSource = false;
                var source = _source;
                _source = null;
                Exception failure = null;
                if (source != null)
                {
                    try
                    {
                        source.Stop();
                    }
                    catch (Exception exception)
                    {
                        failure = exception;
                    }
                }

                if (_usingExistingSource)
                {
                    if (source != null)
                    {
                        try
                        {
                            RestoreExistingState(source);
                        }
                        catch (Exception exception)
                        {
                            if (failure == null)
                            {
                                failure = exception;
                            }
                        }
                    }

                    _arbiter.ReleaseClaim(source);
                }
                else
                {
                    var owner = _sourceOwner;
                    if (owner != null)
                    {
                        DestroyObject(owner);
                    }
                    else if (source != null)
                    {
                        DestroyObject(source);
                    }

                    DiagnosticActiveDedicatedSources--;
                }

                _sourceOwner = null;
                _usingExistingSource = false;
                DiagnosticPlaysStopped++;
                DiagnosticActivePlaybacks--;
                if (failure != null)
                {
                    throw new InvalidOperationException("清理音效失败：" + failure.Message, failure);
                }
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
        /// 同步销毁自己创建的运行时对象（不触碰资产）：退出/Stop 当帧即不残留专用 AudioSource。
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

    /// <summary>
    /// 会话级「目标现有 AudioSource 占用」仲裁（<see cref="ActPlaybackPass"/>）：同一会话的多个音效节点不能同时借用一个
    /// 目标上的同一个空闲 AudioSource（后进入者会覆盖先进入者的 clip），也不能抢占正在播放用户声音的播放器。
    /// 只有未被占用且当前未播放的现有 AudioSource 可被借用；退出时归还占用。会话释放时清空占用表。
    /// </summary>
    internal sealed class ActAudioSourceArbiter : ActPlaybackPass
    {
        private readonly List<AudioSource> _claimed = new List<AudioSource>(2);

        /// <summary>尝试借用目标上已有的空闲 AudioSource；不存在、正在播放或本轮已被占用时返回 null。</summary>
        public AudioSource TryClaimExisting(GameObject target)
        {
            if (target == null)
            {
                return null;
            }

            var existing = target.GetComponent<AudioSource>();
            if (existing == null || existing.isPlaying || !existing.isActiveAndEnabled)
            {
                return null;
            }

            for (var i = 0; i < _claimed.Count; i++)
            {
                if (ReferenceEquals(_claimed[i], existing))
                {
                    return null;
                }
            }

            _claimed.Add(existing);
            return existing;
        }

        /// <summary>归还借用的现有 AudioSource 占用；未占用时无操作。</summary>
        public void ReleaseClaim(AudioSource source)
        {
            if (source == null)
            {
                return;
            }

            for (var i = 0; i < _claimed.Count; i++)
            {
                if (ReferenceEquals(_claimed[i], source))
                {
                    _claimed.RemoveAt(i);
                    return;
                }
            }
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            _claimed.Clear();
        }
    }
}
