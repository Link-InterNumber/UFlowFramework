using System;
using System.Collections.Generic;

namespace PowerCellStudio
{
    /// <summary>
    /// 按显式依赖顺序管理模块生命周期；仅供单线程调用。
    /// <para>Owns registered module lifecycles in dependency order; use from one thread.</para>
    /// </summary>
    public sealed class ModuleRegistry : IDisposable
    {
        private sealed class Entry
        {
            public Type Type;
            public Func<object> Factory;
            public Action<object> Release;
            public Type[] Dependencies;
            public bool DispatchTicks;
            public object Instance;
            public bool EventsRegistered;
        }

        private readonly Dictionary<Type, Entry> _entries = new Dictionary<Type, Entry>();
        private readonly List<Entry> _registrationOrder = new List<Entry>();
        private readonly List<Entry> _initialized = new List<Entry>();
        private bool _initializing;
        private bool _started;
        private bool _disposed;

        /// <summary>
        /// 注册工厂及其依赖；初始化开始后不能注册。
        /// <para>Registers a factory and dependencies before initialization.</para>
        /// </summary>
        public void Register<T>(Func<T> factory, Action<T> release = null, bool dispatchTicks = true,
            params Type[] dependencies) where T : class
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ModuleRegistry));
            if (_initializing || _started)
                throw new InvalidOperationException("Modules cannot be registered after initialization starts.");
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            if (_entries.ContainsKey(typeof(T)))
                throw new InvalidOperationException($"Module {typeof(T).FullName} is already registered.");
            var entry = new Entry
            {
                Type = typeof(T),
                Factory = () => factory(),
                Release = release == null ? null : instance => release((T)instance),
                DispatchTicks = dispatchTicks,
                Dependencies = dependencies == null ? Array.Empty<Type>() : (Type[])dependencies.Clone()
            };
            _entries.Add(entry.Type, entry);
            _registrationOrder.Add(entry);
        }

        /// <summary>
        /// 校验依赖并初始化所有工厂；失败时逆序释放已创建的实例。
        /// <para>Validates dependencies and initializes factories, rolling back on failure.</para>
        /// </summary>
        public void Initialize()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ModuleRegistry));
            if (_initializing || _started)
                throw new InvalidOperationException("Registry is already initialized or initializing.");
            var ordered = new List<Entry>();
            var states = new Dictionary<Type, int>();
            foreach (var entry in _registrationOrder)
                Visit(entry, states, ordered);

            _initializing = true;
            try
            {
                foreach (var entry in ordered)
                    InitializeEntry(entry);
                _started = true;
            }
            catch (Exception initializationError)
            {
                try
                {
                    DisposeEntries();
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("Module initialization and rollback failed.", initializationError, cleanupError);
                }
                throw;
            }
            finally
            {
                _initializing = false;
            }
        }

        public T Get<T>() where T : class
        {
            return _entries.TryGetValue(typeof(T), out var entry) ? entry.Instance as T : null;
        }

        public void Tick(float deltaTime)
        {
            foreach (var entry in _initialized.ToArray())
                if (entry.DispatchTicks && entry.Instance is IExecutionModule module && module.inExecution)
                    module.Execute(deltaTime);
        }

        public void FixedTick(float deltaTime)
        {
            foreach (var entry in _initialized.ToArray())
                if (entry.DispatchTicks && entry.Instance is IFixedExecutionModule module && module.inExecution)
                    module.FixedExecute(deltaTime);
        }

        public void LateTick(float deltaTime)
        {
            foreach (var entry in _initialized.ToArray())
                if (entry.DispatchTicks && entry.Instance is ILaterExecutionModule module && module.inExecution)
                    module.LaterExecute(deltaTime);
        }

        public void GameStart()
        {
            foreach (var entry in _initialized.ToArray())
                if (entry.Instance is IOnGameStartModule module) module.OnGameStart();
        }

        public void GameReset()
        {
            foreach (var entry in _initialized.ToArray())
                if (entry.Instance is IOnGameResetModule module) module.OnGameReset();
        }

        internal void Add<T>(T instance, bool dispatchTicks = true) where T : class, IModule
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ModuleRegistry));
            if (!_started) throw new InvalidOperationException("Registry has not finished initialization.");
            if (_initializing) throw new InvalidOperationException("Cannot add a module during initialization.");
            if (instance == null) throw new ArgumentNullException(nameof(instance));
            var type = instance.GetType();
            if (_entries.ContainsKey(type)) throw new InvalidOperationException($"Module {type.FullName} is already registered.");
            var entry = new Entry
            {
                Type = type,
                Instance = instance,
                DispatchTicks = dispatchTicks,
                Dependencies = Array.Empty<Type>()
            };
            _entries.Add(type, entry);
            _registrationOrder.Add(entry);
            try
            {
                AttachEntry(entry);
            }
            catch (Exception attachError)
            {
                _entries.Remove(type);
                _registrationOrder.Remove(entry);
                try
                {
                    if (entry.EventsRegistered && instance is IEventModule events) events.UnRegisterEvent();
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("Module registration and cleanup failed.", attachError, cleanupError);
                }
                throw;
            }
        }

        internal bool Remove(Type type)
        {
            if (_initializing) throw new InvalidOperationException("Cannot remove a module during initialization.");
            if (!_entries.TryGetValue(type, out var entry) || entry.Instance == null) return false;
            foreach (var other in _initialized)
                if (other != entry && Array.IndexOf(other.Dependencies, type) >= 0)
                    throw new InvalidOperationException($"Cannot remove {type.FullName} while {other.Type.FullName} depends on it.");
            _initialized.Remove(entry);
            _entries.Remove(type);
            _registrationOrder.Remove(entry);
            ReleaseEntry(entry);
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (_initializing) throw new InvalidOperationException("Cannot dispose during initialization.");
            _disposed = true;
            DisposeEntries();
        }

        private void Visit(Entry entry, Dictionary<Type, int> states, List<Entry> ordered)
        {
            if (states.TryGetValue(entry.Type, out var state))
            {
                if (state == 1) throw new InvalidOperationException($"Circular dependency involving {entry.Type.FullName}.");
                return;
            }
            states.Add(entry.Type, 1);
            foreach (var dependency in entry.Dependencies)
            {
                if (dependency == null || !_entries.TryGetValue(dependency, out var required))
                    throw new InvalidOperationException($"Missing dependency {dependency} for {entry.Type.FullName}.");
                Visit(required, states, ordered);
            }
            states[entry.Type] = 2;
            ordered.Add(entry);
        }

        private void InitializeEntry(Entry entry)
        {
            entry.Instance = entry.Factory() ?? throw new InvalidOperationException($"Factory for {entry.Type.FullName} returned null.");
            _initialized.Add(entry);
            if (entry.Instance is IModule module) module.OnInit();
            AttachEntry(entry);
        }

        private void AttachEntry(Entry entry)
        {
            if (entry.Instance is IEventModule events)
            {
                entry.EventsRegistered = true;
                events.RegisterEvent();
            }
            if (entry.DispatchTicks)
            {
                if (entry.Instance is IFixedExecutionModule fixedModule) fixedModule.inExecution = true;
                if (entry.Instance is IExecutionModule executionModule) executionModule.inExecution = true;
                if (entry.Instance is ILaterExecutionModule laterModule) laterModule.inExecution = true;
            }
            if (!_initialized.Contains(entry)) _initialized.Add(entry);
        }

        private void DisposeEntries()
        {
            List<Exception> errors = null;
            for (var i = _initialized.Count - 1; i >= 0; i--)
            {
                try { ReleaseEntry(_initialized[i]); }
                catch (Exception error) { (errors ?? (errors = new List<Exception>())).Add(error); }
            }
            _initialized.Clear();
            if (errors != null) throw new AggregateException("One or more modules failed to dispose.", errors);
        }

        private static void ReleaseEntry(Entry entry)
        {
            var instance = entry.Instance;
            entry.Instance = null;
            Exception eventError = null;
            try
            {
                if (entry.EventsRegistered && instance is IEventModule events) events.UnRegisterEvent();
            }
            catch (Exception error)
            {
                eventError = error;
            }
            finally
            {
                entry.EventsRegistered = false;
            }
            try
            {
                if (entry.Release != null) entry.Release(instance);
                else if (instance is IDisposable disposable) disposable.Dispose();
            }
            catch (Exception error)
            {
                if (eventError != null) throw new AggregateException(eventError, error);
                throw;
            }
            if (eventError != null) throw eventError;
        }
    }
}
