using System;
using UnityEngine.SceneManagement;

namespace PowerCellStudio
{
    public partial class AssetsBundleManager
    {
        public void LoadScene(string sceneName, Action onComplete, Action onFailed, bool unLoadOtherScene = false)
        {
            var handler = SceneManager.LoadSceneAsync(sceneName, unLoadOtherScene ? LoadSceneMode.Single : LoadSceneMode.Additive);
            handler.completed += (operation) =>
            {
                if (operation.isDone)
                {
                    onComplete?.Invoke();
                }
                else
                {
                    onFailed?.Invoke();
                }
            };
        }

        public void UnloadScene(string name)
        {
            SceneManager.UnloadSceneAsync(name);
        }
    }
}