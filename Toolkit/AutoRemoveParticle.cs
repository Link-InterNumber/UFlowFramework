using UnityEngine;

namespace PowerCellStudio
{
    public class AutoRemoveParticle : MonoBehaviour
    {
        public bool destroyOnEnd = true;

        private float _playTime;
        private float _playTimeCountDown;

        private ParticleSystem _particleSystemRoot;

        private void Awake()
        {
            var particles = gameObject.GetComponents<ParticleSystem>();
            _particleSystemRoot = particles[0];
            var playTime = 0f;
            for (var i = 0; i < particles.Length; i++)
            {
                var parMain = particles[i].main;
                var time = (parMain.startDelayMultiplier + parMain.duration) 
                           / Mathf.Max(0.1f, parMain.simulationSpeed);
                playTime = Mathf.Max(time, playTime);
            }
            _playTime = playTime;
            _playTimeCountDown = _playTime;
        }

        private void OnEnable()
        {
            if (_particleSystemRoot == null)
            {
                _playTimeCountDown = _playTime;
            }
        }

        private void Update()
        {
            if (_playTime <= 0f || _playTimeCountDown <= 0) return;
            if (_particleSystemRoot == null)
            {
                _playTimeCountDown -= Time.deltaTime;
                if (_playTimeCountDown <= 0)
                {
                    if (destroyOnEnd) GameObject.Destroy(gameObject);
                    else gameObject.SetActive(false);
                }
            }
            else if (_particleSystemRoot.totalTime >= _playTime)
            {
                if (destroyOnEnd) GameObject.Destroy(gameObject);
                else gameObject.SetActive(false);
            }
        }
    }
}