using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>Shared, ordered log for the recording probe nodes (semantics tests only; allocates strings on purpose).</summary>
    public static class ProbeLog
    {
        public static readonly List<string> Entries = new List<string>();

        public static void Clear()
        {
            Entries.Clear();
        }

        public static string Fmt(float value)
        {
            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        public static void Add(string tag, string kind, float time, float value)
        {
            Entries.Add(tag + ":" + kind + "@" + Fmt(time) + "/" + Fmt(value));
        }

        public static string Joined()
        {
            return string.Join("\n", Entries);
        }
    }

    /// <summary>Ordered log for pass hooks.</summary>
    public static class PassLog
    {
        public static readonly List<string> Entries = new List<string>();

        public static void Clear()
        {
            Entries.Clear();
        }

        public static void Add(string entry)
        {
            Entries.Add(entry);
        }

        public static string Joined()
        {
            return string.Join("\n", Entries);
        }
    }

    /// <summary>
    /// 语义测试用探针节点：把 Prepare/Enter/Tick/Exit/FixedStep/RoundReset/Dispose 记录到 <see cref="ProbeLog"/>，
    /// 并可模拟同步/异步准备、准备失败与钩子异常。会分配字符串，因此不用于零分配基准。
    /// </summary>
    [Serializable]
    public sealed class KernelProbeNode : ActNode
    {
        public string tag = "probe";
        public bool log = true;
        public bool asyncPrepare;
        public bool failPrepare;
        public string prepareError;
        public bool throwOnEnter;
        public bool throwOnTick;
        public bool throwOnExit;
        public bool throwOnCreate;
        public bool returnNullRuntime;
        public bool throwOnPrepare;
        public string warningText;

        [NonSerialized] public int CreateRuntimeCalls;
        [NonSerialized] public KernelProbeRuntime LastRuntime;
        [NonSerialized] public ActNodeCompileContext LastCompileContext;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            CreateRuntimeCalls++;
            LastCompileContext = context;
            if (throwOnCreate)
            {
                throw new InvalidOperationException("probe create boom");
            }

            if (returnNullRuntime)
            {
                return null;
            }

            LastRuntime = new KernelProbeRuntime(this, context);
            return LastRuntime;
        }

        public override void Validate(ActNodeValidationContext context)
        {
            if (!string.IsNullOrEmpty(warningText))
            {
                context.Warning(warningText);
            }
        }
    }

    public sealed class KernelProbeRuntime : ActNodeRuntime
    {
        private readonly KernelProbeNode _node;
        private readonly ActNodeCompileContext _context;
        private readonly ActPlayback _playback;
        private readonly bool _log;
        private Action<bool> _pendingPrepare;

        public string Tag => _node.tag;

        public KernelProbeRuntime(KernelProbeNode node, ActNodeCompileContext context)
        {
            _node = node;
            _context = context;
            _playback = context != null ? context.Playback : null;
            _log = node.log;
        }

        public int PrepareCalls { get; private set; }
        public int EnterCalls { get; private set; }
        public int TickCalls { get; private set; }
        public int ExitCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public int FixedStepCalls { get; private set; }
        public int RoundResetCalls { get; private set; }
        public float LastEnterLocal { get; private set; } = float.NaN;
        public float LastTickLocal { get; private set; } = float.NaN;
        public float LastExitLocal { get; private set; } = float.NaN;
        public float FixedStepTotal { get; private set; }
        public bool PreparePending => _pendingPrepare != null;
        public readonly List<float> TickLocals = new List<float>();
        public readonly List<float> EnterLocals = new List<float>();
        public readonly List<float> ExitLocals = new List<float>();

        private float Now => _playback != null ? _playback.Time : 0f;

        private void Log(string kind, float value)
        {
            if (_log)
            {
                ProbeLog.Add(_node.tag, kind, Now, value);
            }
        }

        public void CompletePrepare(bool ok, string error = null)
        {
            var callback = _pendingPrepare;
            _pendingPrepare = null;
            if (!string.IsNullOrEmpty(error))
            {
                _context.Error(error);
            }

            callback?.Invoke(ok);
        }

        public override void Prepare(Action<bool> complete)
        {
            PrepareCalls++;
            Log("prepare", 0f);
            if (_node.throwOnPrepare)
            {
                throw new InvalidOperationException("probe prepare boom");
            }

            if (_node.failPrepare || _node.prepareError != null)
            {
                if (!string.IsNullOrEmpty(_node.prepareError))
                {
                    _context.Error(_node.prepareError);
                }

                complete?.Invoke(false);
                return;
            }

            if (_node.asyncPrepare)
            {
                _pendingPrepare = complete;
                return;
            }

            complete?.Invoke(true);
        }

        public override void OnEnter(float localTime)
        {
            EnterCalls++;
            LastEnterLocal = localTime;
            EnterLocals.Add(localTime);
            Log("enter", localTime);
            if (_node.throwOnEnter)
            {
                throw new InvalidOperationException("probe enter boom");
            }
        }

        public override void OnTick(float localTime)
        {
            TickCalls++;
            LastTickLocal = localTime;
            TickLocals.Add(localTime);
            Log("tick", localTime);
            if (_node.throwOnTick)
            {
                throw new InvalidOperationException("probe tick boom");
            }
        }

        public override void OnExit(float localTime)
        {
            ExitCalls++;
            LastExitLocal = localTime;
            ExitLocals.Add(localTime);
            Log("exit", localTime);
            if (_node.throwOnExit)
            {
                throw new InvalidOperationException("probe exit boom");
            }
        }

        public override void OnFixedStep(float fixedDeltaTime)
        {
            FixedStepCalls++;
            FixedStepTotal += fixedDeltaTime;
            Log("fixed", fixedDeltaTime);
        }

        public override void OnRoundReset()
        {
            RoundResetCalls++;
            Log("reset", 0f);
        }

        public override void Dispose()
        {
            DisposeCalls++;
            Log("dispose", 0f);
        }
    }

    /// <summary>零分配计数探针：所有钩子只递增整数字段；用于性能/稀疏/0 B 基准。</summary>
    [Serializable]
    public sealed class CountingProbeNode : ActNode
    {
        [NonSerialized] public CountingProbeRuntime LastRuntime;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            var runtime = new CountingProbeRuntime();
            LastRuntime = runtime;
            return runtime;
        }
    }

    public sealed class CountingProbeRuntime : ActNodeRuntime
    {
        // 全局汇总（测试断言“每帧只 Tick 活跃节点”用）；整数递增不分配。
        [NonSerialized] public static long TotalEnters;
        [NonSerialized] public static long TotalTicks;
        [NonSerialized] public static long TotalExits;

        public int EnterCount;
        public int TickCount;
        public int ExitCount;
        public int FixedStepCount;
        public int RoundResetCount;
        public float LastLocal;

        public static void ResetTotals()
        {
            TotalEnters = 0;
            TotalTicks = 0;
            TotalExits = 0;
        }

        public override void OnEnter(float localTime)
        {
            EnterCount++;
            TotalEnters++;
            LastLocal = localTime;
        }

        public override void OnTick(float localTime)
        {
            TickCount++;
            TotalTicks++;
            LastLocal = localTime;
        }

        public override void OnExit(float localTime)
        {
            ExitCount++;
            TotalExits++;
            LastLocal = localTime;
        }

        public override void OnFixedStep(float fixedDeltaTime)
        {
            FixedStepCount++;
        }

        public override void OnRoundReset()
        {
            RoundResetCount++;
        }
    }

    /// <summary>
    /// 通道接缝探针节点：在 CreateRuntime 中通过 <see cref="ActPlayback.AddPass"/> 注册一个记录钩子的
    /// <see cref="RecordingPass"/>，自身运行时也把生命周期写入 <see cref="ProbeLog"/>，用于验证通道钩子顺序。
    /// </summary>
    [Serializable]
    public sealed class PassProbeNode : ActNode
    {
        public string tag = "pass";
        [NonSerialized] public RecordingPass LastPass;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            var pass = new RecordingPass(tag, context.Playback);
            context.Playback.AddPass(pass);
            LastPass = pass;
            return new PassNodeRuntime(tag, context.Playback);
        }

        private sealed class PassNodeRuntime : ActNodeRuntime
        {
            private readonly string _tag;
            private readonly ActPlayback _playback;

            public PassNodeRuntime(string tag, ActPlayback playback)
            {
                _tag = tag;
                _playback = playback;
            }

            private float Now => _playback != null ? _playback.Time : 0f;

            public override void OnEnter(float localTime)
            {
                ProbeLog.Add(_tag, "enter", Now, localTime);
            }

            public override void OnTick(float localTime)
            {
                ProbeLog.Add(_tag, "tick", Now, localTime);
            }

            public override void OnExit(float localTime)
            {
                ProbeLog.Add(_tag, "exit", Now, localTime);
            }

            public override void OnFixedStep(float fixedDeltaTime)
            {
                ProbeLog.Add(_tag, "fixed", Now, fixedDeltaTime);
            }

            public override void OnRoundReset()
            {
                ProbeLog.Add(_tag, "reset", Now, 0f);
            }

            public override void Dispose()
            {
                ProbeLog.Add(_tag, "dispose", Now, 0f);
            }
        }
    }

    public sealed class RecordingPass : ActPlaybackPass
    {
        private readonly string _tag;
        private readonly ActPlayback _playback;

        public RecordingPass(string tag, ActPlayback playback = null)
        {
            _tag = tag;
            _playback = playback;
        }

        private float Now => _playback != null ? _playback.Time : 0f;

        public int EvaluateCalls { get; private set; }
        public int RoundResetCalls { get; private set; }
        public int FixedStepCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public float LastEvaluateTime { get; private set; } = float.NaN;
        public float LastFixedStep { get; private set; } = float.NaN;

        public override void OnAfterEvaluate(float time)
        {
            EvaluateCalls++;
            LastEvaluateTime = time;
            PassLog.Add(_tag + ":eval@" + ProbeLog.Fmt(time));
            ProbeLog.Add(_tag, "eval", Now, 0f);
        }

        public override void OnRoundReset()
        {
            RoundResetCalls++;
            PassLog.Add(_tag + ":reset");
            ProbeLog.Add(_tag, "preset", Now, 0f);
        }

        public override void OnFixedStep(float fixedDeltaTime)
        {
            FixedStepCalls++;
            LastFixedStep = fixedDeltaTime;
            PassLog.Add(_tag + ":fixed@" + ProbeLog.Fmt(fixedDeltaTime));
            ProbeLog.Add(_tag, "pfixed", Now, fixedDeltaTime);
        }

        public override void Dispose()
        {
            DisposeCalls++;
            PassLog.Add(_tag + ":dispose");
            ProbeLog.Add(_tag, "pdispose", Now, 0f);
        }
    }

    /// <summary>
    /// 可控 fake 加载器：记录创建/归还/加载调用，供 Runner 的加载器所有权与注入接缝测试使用。
    /// Controllable fake loader for runner loader-ownership and injection-seam tests.
    /// </summary>
    public sealed class ControlledAssetLoader : IAssetLoader
    {
        public int index { get; set; } = 9100;
        public bool spawned { get; private set; }
        public string tag { get; set; }
        public int InitCalls { get; private set; }
        public int DeinitCalls { get; private set; }
        public int ReleaseCalls { get; private set; }
        public int LoadCalls { get; private set; }
        public readonly List<string> LoadedAddresses = new List<string>();

        public void Init()
        {
            spawned = true;
            InitCalls++;
        }

        public void Deinit()
        {
            spawned = false;
            DeinitCalls++;
        }

        public bool Release(string address)
        {
            ReleaseCalls++;
            return true;
        }

        public bool IsLoading(string address) => false;

        public bool IsAnyLoading() => false;

        public void LoadAsync<T>(string address, OnLoadSuccess<T> onSuccess, OnLoadFailed onFail = null)
            where T : UnityEngine.Object
        {
            LoadCalls++;
            LoadedAddresses.Add(address);
        }

#if !UNITY_WEBGL
        public Task<T> LoadTask<T>(string address) where T : UnityEngine.Object => Task.FromResult<T>(null);
#endif

        public LoaderYieldInstruction<T> LoadAsYieldInstruction<T>(string address) where T : UnityEngine.Object => null;

        public void AsyncLoadNInstantiate(string address, OnLoadSuccess<GameObject> onSuccess,
            OnLoadFailed onFail = null)
        {
            LoadCalls++;
        }

        public void AsyncLoadNInstantiate(string address, Transform parent, OnLoadSuccess<GameObject> onSuccess,
            OnLoadFailed onFail = null)
        {
            LoadCalls++;
        }

        public void LoadAllAsync<T>(string label, OnLoadSuccess<IList<T>> onSuccess, OnLoadFailed onFail = null)
            where T : UnityEngine.Object
        {
            LoadCalls++;
        }

#if UNITY_EDITOR
        public IEnumerable<string> GetAllLoadedAssets() => Array.Empty<string>();
#endif
    }

    /// <summary>性能基准用目标组件：预分配数值通道缓冲，供零分配写入探针与通道 pass 使用。</summary>
    public sealed class ActBenchTarget : MonoBehaviour
    {
        public float[] values = new float[1024];
        public float[] buffer = new float[1024];
    }

    /// <summary>
    /// 代表性求值负载探针（非内置节点）：模拟数值属性类节点在每次 OnTick 做曲线插值并把结果写入目标组件字段，
    /// 所有引用在 CreateRuntime 时解析一次；OnEnter/OnTick/OnExit 只做浮点运算与一次数组写入，不分配。
    /// Used only by the 04 performance benchmark as a stand-in for the numeric/Transform built-ins delivered in 05/06.
    /// </summary>
    [Serializable]
    public sealed class WorkProbeNode : ActNode
    {
        public int channel;
        public float from;
        public float to;

        [NonSerialized] public int RuntimeCount;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            RuntimeCount++;
            return new WorkProbeRuntime(this, context.Target);
        }
    }

    public sealed class WorkProbeRuntime : ActNodeRuntime
    {
        private readonly float[] _values;
        private readonly int _channel;
        private readonly float _length;
        private readonly float _from;
        private readonly float _to;

        public WorkProbeRuntime(WorkProbeNode node, GameObject target)
        {
            var bench = target != null ? target.GetComponent<ActBenchTarget>() : null;
            _values = bench != null ? bench.values : null;
            _channel = node.channel;
            _length = node.length;
            _from = node.from;
            _to = node.to;
        }

        public override void OnEnter(float localTime)
        {
            var values = _values;
            if (values != null)
            {
                values[_channel] = _from;
            }
        }

        public override void OnTick(float localTime)
        {
            var u = localTime / _length;
            if (u < 0f)
            {
                u = 0f;
            }
            else if (u > 1f)
            {
                u = 1f;
            }

            var smooth = u * u * (3f - 2f * u);
            var values = _values;
            if (values != null)
            {
                values[_channel] = _from + (_to - _from) * smooth;
            }
        }

        public override void OnExit(float localTime)
        {
            var values = _values;
            if (values != null)
            {
                values[_channel] = _to;
            }
        }
    }

    /// <summary>会话级通道合成探针：每次求值结束对 <paramref name="count"/> 个通道做一次合并写回（零分配）。</summary>
    public sealed class ComposePass : ActPlaybackPass
    {
        private readonly float[] _values;
        private readonly float[] _buffer;
        private readonly int _count;

        public ComposePass(ActBenchTarget target, int count)
        {
            _values = target != null ? target.values : null;
            _buffer = target != null ? target.buffer : null;
            _count = count;
        }

        public override void OnAfterEvaluate(float time)
        {
            var values = _values;
            var buffer = _buffer;
            if (values == null || buffer == null)
            {
                return;
            }

            var count = _count;
            for (var i = 0; i < count; i++)
            {
                values[i] = values[i] * 0.5f + buffer[i] * 0.5f;
            }
        }
    }

    /// <summary>运行时/内核测试基类：每个测试一个临时目标 GO + Runner（关闭自动更新，手动 Tick）。</summary>
    public abstract class ActRuntimeTestBase
    {
        private readonly List<GameObject> _extraObjects = new List<GameObject>();

        protected GameObject Target { get; private set; }
        protected ActRunner Runner { get; private set; }

        [SetUp]
        public void RuntimeTestSetUp()
        {
            ProbeLog.Clear();
            PassLog.Clear();
            Target = new GameObject("Act04_Target");
            Runner = Target.AddComponent<ActRunner>();
            Runner.AutoUpdate = false;
        }

        [TearDown]
        public void RuntimeTestTearDown()
        {
            for (var i = 0; i < _extraObjects.Count; i++)
            {
                if (_extraObjects[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_extraObjects[i]);
                }
            }

            _extraObjects.Clear();
            if (Target != null)
            {
                UnityEngine.Object.DestroyImmediate(Target);
            }

            Target = null;
            Runner = null;
            ProbeLog.Clear();
            PassLog.Clear();
        }

        protected GameObject NewGameObject(string name)
        {
            var go = new GameObject(name);
            _extraObjects.Add(go);
            return go;
        }

        protected ActRunner NewRunner(string name, out GameObject go)
        {
            go = NewGameObject(name);
            var runner = go.AddComponent<ActRunner>();
            runner.AutoUpdate = false;
            return runner;
        }

        protected static ActTrack AddTrack(ActAsset asset)
        {
            var track = ActTrack.CreateDefault(asset.tracks.Count + 1);
            asset.tracks.Add(track);
            return track;
        }

        protected ActPlayback CompilePrepared(ActAsset asset, IAssetLoader loader = null, ActRunner runner = null)
        {
            var playback = ActPlayback.Compile(asset, Target, runner, loader);
            Assert.That(playback.HasErrors, Is.False, DescribeProblems(playback));
            var completed = playback.Prepare(null);
            Assert.That(completed, Is.True, "Probe sessions prepare synchronously.");
            Assert.That(playback.IsPrepared, Is.True, DescribeProblems(playback));
            return playback;
        }

        protected static string DescribeProblems(ActPlayback playback)
        {
            var parts = new List<string>();
            var problems = playback.Problems;
            for (var i = 0; i < problems.Count; i++)
            {
                var problem = problems[i];
                parts.Add((problem.IsError ? "Error" : "Warning") + " T" + problem.TrackIndex + " N" +
                          problem.NodeIndex + " [" + problem.NodeId + "]: " + problem.Message);
            }

            return string.Join(" | ", parts);
        }

        protected static string DescribeProblems(IReadOnlyList<ActProblem> problems)
        {
            var parts = new List<string>();
            for (var i = 0; i < problems.Count; i++)
            {
                var problem = problems[i];
                parts.Add((problem.IsError ? "Error" : "Warning") + " T" + problem.TrackIndex + " N" +
                          problem.NodeIndex + " [" + problem.NodeId + "]: " + problem.Message);
            }

            return string.Join(" | ", parts);
        }

        protected static string JoinedLog()
        {
            return ProbeLog.Joined();
        }

        /// <summary>按事件类别（enter/tick/exit/prepare/fixed/reset/dispose）过滤有序探针日志。</summary>
        protected static List<string> Trace(params string[] kinds)
        {
            var set = new HashSet<string>(kinds, StringComparer.Ordinal);
            var result = new List<string>();
            for (var i = 0; i < ProbeLog.Entries.Count; i++)
            {
                var entry = ProbeLog.Entries[i];
                var colon = entry.IndexOf(':');
                var at = colon < 0 ? -1 : entry.IndexOf('@', colon + 1);
                if (colon < 0 || at < 0)
                {
                    continue;
                }

                if (set.Contains(entry.Substring(colon + 1, at - colon - 1)))
                {
                    result.Add(entry);
                }
            }

            return result;
        }

        /// <summary>按节点 tag 过滤探针日志。</summary>
        protected static List<string> TraceTag(string tag)
        {
            var prefix = tag + ":";
            var result = new List<string>();
            for (var i = 0; i < ProbeLog.Entries.Count; i++)
            {
                if (ProbeLog.Entries[i].StartsWith(prefix, StringComparison.Ordinal))
                {
                    result.Add(ProbeLog.Entries[i]);
                }
            }

            return result;
        }
    }
}
