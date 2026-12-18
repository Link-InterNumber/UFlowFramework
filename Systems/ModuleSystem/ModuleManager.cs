using System;
using System.Collections.Generic;
using System.ComponentModel;
using UnityEngine;

namespace PowerCellStudio
{
    [DonotInitModuleAutoly]
    public class ModuleManager : MonoSingleton<ModuleManager>
    {
#if UNITY_EDITOR
        [Serializable]
        public class ModuleInfo
        {
            [ReadOnly(true)] public string name;
            [ReadOnly(true)] public GameObject mono;
            [ReadOnly(true)] public bool inExecution;
            [ReadOnly(true)] public bool inLaterExecution;
        }
        public List<ModuleInfo> moduleInfos = new List<ModuleInfo>();
#endif
        private readonly ModuleRegistry _registry = new ModuleRegistry();
        private EventManager _events;

        public static void Create()
        {
            Create(null);
        }

        public static void Create(Action<ModuleRegistry> configure)
        {
            var go = new GameObject("ModuleManager");
            var manager = go.AddComponent<ModuleManager>();
            try
            {
                manager.Init(configure);
            }
            catch
            {
                Destroy(go);
                throw;
            }
        }

        private void Init(Action<ModuleRegistry> configure)
        {
            DontDestroyOnLoad(gameObject);
            RegisterDefaults(_registry);
            configure?.Invoke(_registry);
            _registry.Initialize();
            _events = _registry.Get<EventManager>();
            _events.onStartGame.AddListener(OnStartGame);
            _events.onResetGame.AddListener(OnResetGame);
        }

        private void RegisterDefaults(ModuleRegistry registry)
        {
            registry.Register(() => EventManager.instance ?? throw new InvalidOperationException("EventManager must be created before ModuleManager."));
            RegisterSingleton<PoolManager>(registry, typeof(EventManager));
            RegisterSingleton<SaveManager>(registry);
            RegisterSingleton<LocalizationManager>(registry);
            RegisterSingleton<NotifyManager>(registry, typeof(EventManager));
            RegisterSingleton<FlowManager>(registry, typeof(EventManager));
            RegisterSingleton<GuidanceManager>(registry, typeof(EventManager));
            RegisterSingleton<TimeManager>(registry, typeof(EventManager));
            RegisterSingleton<RuntimeDataManager>(registry, typeof(EventManager));
            RegisterMono(registry, () => ApplicationManager.instance);
            RegisterMono(registry, () => AudioManager.instance);
            RegisterMono(registry, () => UIManager.instance);
        }

        private static void RegisterSingleton<T>(ModuleRegistry registry, params Type[] dependencies)
            where T : SingletonBase<T>, new()
        {
            registry.Register(() =>
            {
                if (SingletonBase<T>.instance == null) SingletonBase<T>.instance = new T();
                return SingletonBase<T>.instance;
            }, dependencies: dependencies);
        }

        private void RegisterMono<T>(ModuleRegistry registry, Func<T> current) where T : MonoBehaviour
        {
            GameObject owned = null;
            registry.Register(() =>
            {
                var existing = current();
                if (existing) return existing;
                owned = new GameObject(typeof(T).Name);
                try
                {
                    owned.transform.SetParent(transform);
                    return owned.AddComponent<T>();
                }
                catch
                {
                    Destroy(owned);
                    owned = null;
                    throw;
                }
            }, _ =>
            {
                if (owned) Destroy(owned);
            }, dispatchTicks: false);
        }

        protected override void Deinit()
        {
            if (_events != null)
            {
                _events.onStartGame.RemoveListener(OnStartGame);
                _events.onResetGame.RemoveListener(OnResetGame);
                _events = null;
            }
            _registry.Dispose();
#if UNITY_EDITOR
            moduleInfos.Clear();
#endif
            base.Deinit();
        }

        private void OnStartGame() => _registry.GameStart();
        private void OnResetGame() => _registry.GameReset();

        public void AddModule<T>(T module) where T : class, IModule =>
            _registry.Add(module, !(module is MonoBehaviour));

        public void RemoveModule<T>() where T : class, IModule => _registry.Remove(typeof(T));

        public T GetModule<T>() where T : class, IModule
        {
            var module = _registry.Get<T>();
            if (module == null) ModuleLogger.LogError<T>($"Module {typeof(T).Name} not found.");
            return module;
        }

        public T GetOrAddModule<T>() where T : class, IModule, new()
        {
            var existing = _registry.Get<T>();
            if (existing != null) return existing;
            var module = new T();
            if (module is ISingletonRegistration singleton) singleton.RegisterSingleton();
            try
            {
                module.OnInit();
                _registry.Add(module, !(module is MonoBehaviour));
            }
            catch { module.Dispose(); throw; }
            return module;
        }

        private void FixedUpdate() => _registry.FixedTick(Time.fixedDeltaTime);
        private void Update() => _registry.Tick(Time.deltaTime);
        private void LateUpdate() => _registry.LateTick(Time.deltaTime);
    }
}
