using System;
using UnityEngine;

namespace PowerCellStudio
{
    /// <summary>
    /// 通过配置本组件让粒子播放可以形成入场、循环、出场等效果
    /// 
    /// </summary>
    [RequireComponent(typeof(ParticleSystem))]
    public class ParticlePlayAction : MonoBehaviour
    {
        [Serializable]
        public struct ParticlePlayConfig
        {
            public string state;
            public float startTime;
            public float duration;
            public bool loop;
        }

        [SerializeField]
        public ParticlePlayConfig[] configs;
        public bool playOnEnable;
        public bool ignoreTimeScale;

        private ParticleSystem _particleRoot;
        private ParticlePlayConfig _currentConfig;
        private float _currentPlayTime;
        private bool _isPlaying;

#if UNITY_EDITOR
        public int testIndex;

        [TestButton]
        public void Test()
        {
            TriggerByIndex(testIndex);
        }
#endif

        private void Awake()
        {
            _particleRoot = GetComponent<ParticleSystem>();
        }

        private void OnDestroy()
        {
            _particleRoot = null;
            configs = null;
        }

        private void OnEnable()
        {
            _particleRoot.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            _currentPlayTime = 0;
            if (playOnEnable && _particleRoot != null && configs != null && configs.Length > 0)
            {
                SetCurrentConfig(configs[0]);
            }
        }

        private void OnDisable()
        {
            _isPlaying = false;
        }

        private void Update()
        {
            if (!_isPlaying) return;
            if (_particleRoot == null) return;
            if (_currentConfig.duration == 0) return;
            if (_currentPlayTime >= _currentConfig.startTime + _currentConfig.duration)
            {
                if (!_currentConfig.loop) return;
                _currentPlayTime = _currentConfig.startTime;
                _particleRoot.Simulate(_currentPlayTime, true, true);
                return;
            }
            // 手动控制粒子播放
            var dt = ignoreTimeScale ? Time.unscaledDeltaTime : Time.deltaTime;
            _particleRoot.Simulate(dt, true, false);
            _currentPlayTime += dt;
        }
        
        private void SetCurrentConfig(ParticlePlayConfig config)
        {
            _currentConfig = config;
            if (_currentPlayTime >= config.startTime + config.duration || !_isPlaying)
            {
                _currentPlayTime = config.startTime;
                _particleRoot.Simulate(_currentPlayTime, true, true);
                _isPlaying = true;
            }
        }

        public bool IsPlaying
        {
            get => _isPlaying;
            set
            {
                if (_currentConfig.duration == 0) return;
                _isPlaying = value;
            }
        }

        public bool TriggerState(string stateName)
        {
            if (string.IsNullOrEmpty(stateName)) return false;
            if (configs == null || configs.Length == 0) return false;
            if (stateName == _currentConfig.state) return true;
            for (var i = 0; i < configs.Length; i++)
            {
                var config = configs[i];
                if (config.state == stateName)
                {
                    SetCurrentConfig(config);
                    return true;
                }
            }
            return false;
        }

        public bool TriggerByIndex(int index)
        {
            if (configs == null || configs.Length == 0) return false;
            if (index >= 0 && index < configs.Length)
            {
                SetCurrentConfig(configs[index]);
                return true;
            }
            return false;
        }
    }
}
