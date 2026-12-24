using System;
using System.Collections.Generic;
using System.Text;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 隔离 Act 预览场景（Unity Preview Scene）与预览渲染相机的基础设施：建立不可保存的预览场景与专用相机/灯光根，
    /// 按句柄重新获取（域重载 / Play 模式往返后），关闭并清理遗留预览场景；相机只渲染该预览场景的克隆层。
    /// Infrastructure for the unsaveable Act preview scene and its dedicated render camera: creation, re-acquisition by
    /// scene handle (after domain reload / Play-mode round-trip), stale-scene reconciliation and camera framing.
    /// </summary>
    public static class ActPreviewScene
    {
        public const string SceneName = "Act Preview";
        public const string RootName = "ActPreviewSceneRoot";
        public const string CameraName = "ActPreviewCamera";
        public const string LightName = "ActPreviewLight";
        public const string RenderTextureName = "ActPreviewView";
        // 预览克隆名后缀与运行时宿主共用同一常量，保证域重载后仍可辨识克隆。
        public const string CloneSuffix = ActPreviewRuntimeHost.CloneSuffix;

        /// <summary>预览克隆专用渲染层：项目 Layer 31 未命名未使用；克隆子树与预览相机都只用这一层，保证画面只有克隆。</summary>
        public const int RenderLayer = 31;

        private const string HandlesKey = "UFlow.ActEditor.PreviewScene.Handles";

        private static readonly Color BackgroundColor = new Color(0.075f, 0.085f, 0.105f, 1f);
        private static readonly HashSet<int> ClaimedHandles = new HashSet<int>();

        /// <summary>新建一个名为「Act Preview」的 Unity 预览场景，并在其中建立根、相机与方向光。不改变活动场景与已加载场景集合。</summary>
        public static Scene Create(out GameObject root, out Camera camera, out Light light)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                scene.name = SceneName;
            }
            catch (Exception)
            {
                // 预览场景名只是可辨识辅助；个别 Unity 版本不允许改名时继续，根/对象仍可辨识。
            }

            root = new GameObject(RootName);
            SceneManager.MoveGameObjectToScene(root, scene);

            var cameraObject = new GameObject(CameraName);
            SceneManager.MoveGameObjectToScene(cameraObject, scene);
            camera = cameraObject.AddComponent<Camera>();
            ConfigureCamera(camera, scene, RenderLayer);
            camera.transform.position = new Vector3(2.2f, 1.6f, -2.4f);
            camera.transform.LookAt(Vector3.zero);

            var lightObject = new GameObject(LightName);
            SceneManager.MoveGameObjectToScene(lightObject, scene);
            light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.2f;
            light.transform.rotation = Quaternion.Euler(38f, -32f, 0f);

            RegisterHandle(scene.handle);
            return scene;
        }

        /// <summary>配置预览相机：背景色、视场角、仅渲染 <paramref name="renderLayer"/> 层（EditMode 下再叠加预览场景剔除掩码）。</summary>
        public static void ConfigureCamera(Camera camera, Scene scene, int renderLayer)
        {
            if (camera == null)
            {
                return;
            }

            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = BackgroundColor;
            camera.fieldOfView = 35f;
            camera.nearClipPlane = 0.02f;
            camera.farClipPlane = 500f;
            camera.cullingMask = 1 << renderLayer;
            camera.allowHDR = false;
            camera.allowMSAA = true;
            camera.enabled = true;
            try
            {
                camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(scene);
            }
            catch (Exception)
            {
                // 某些场景类型不支持自定义剔除掩码；仍保留普通渲染。
            }
        }

        /// <summary>域重载前的预览场景句柄写入 SessionState，供下一个域核对哪些预览场景是遗留的。</summary>
        private static void PersistHandles()
        {
            var builder = new StringBuilder();
            foreach (var handle in ClaimedHandles)
            {
                if (builder.Length > 0)
                {
                    builder.Append(',');
                }

                builder.Append(handle);
            }

            SessionState.SetString(HandlesKey, builder.ToString());
        }

        /// <summary>登记当前域拥有的预览场景句柄。Dispose 时注销。</summary>
        public static void RegisterHandle(int handle)
        {
            if (handle != 0 && ClaimedHandles.Add(handle))
            {
                PersistHandles();
            }
        }

        /// <summary>注销已关闭的预览场景句柄。</summary>
        public static void UnregisterHandle(int handle)
        {
            if (ClaimedHandles.Remove(handle))
            {
                PersistHandles();
            }
        }

        /// <summary>
        /// 域加载后的遗留预览场景核对：上一个域登记、但本域没有任何控制器认领的「Act Preview」预览场景是域重载/异常中断留下的
        /// 孤儿，关闭它们；其它工具或 SceneView 的预览场景不受影响。返回关闭数量。
        /// </summary>
        public static int ReconcileStaleHandles()
        {
            var raw = SessionState.GetString(HandlesKey, string.Empty);
            if (string.IsNullOrEmpty(raw))
            {
                return 0;
            }

            var closed = 0;
            var parts = raw.Split(',');
            for (var i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], out var handle) || handle == 0 || ClaimedHandles.Contains(handle))
                {
                    continue;
                }

                if (ClosePreviewSceneByHandle(handle))
                {
                    closed++;
                }
            }

            PersistHandles();
            return closed;
        }

        private static bool ClosePreviewSceneByHandle(int handle)
        {
            var all = Resources.FindObjectsOfTypeAll<GameObject>();
            for (var i = 0; i < all.Length; i++)
            {
                var candidate = all[i];
                if (candidate == null)
                {
                    continue;
                }

                var sc = candidate.scene;
                if (!sc.IsValid() || sc.handle != handle || !EditorSceneManager.IsPreviewScene(sc))
                {
                    continue;
                }

                if (!IsOurMarkerObject(candidate.name))
                {
                    continue;
                }

                try
                {
                    return EditorSceneManager.ClosePreviewScene(sc);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[ActPreviewScene] 关闭遗留预览场景失败：" + exception.Message);
                    return false;
                }
            }

            return false;
        }

        private static bool IsOurMarkerObject(string name)
        {
            return name == SceneName || name == RootName || name == CameraName || name == LightName ||
                   (name != null && name.EndsWith(CloneSuffix, StringComparison.Ordinal));
        }

        /// <summary>按场景句柄找到属于我们的预览场景及其根/相机/灯光；用于域重载或 Play 往返后重新接管。</summary>
        public static bool TryFindByHandle(int handle, out Scene scene, out GameObject root, out Camera camera, out Light light)
        {
            scene = default(Scene);
            root = null;
            camera = null;
            light = null;
            if (handle == 0)
            {
                return false;
            }

            var all = Resources.FindObjectsOfTypeAll<GameObject>();
            for (var i = 0; i < all.Length; i++)
            {
                var candidate = all[i];
                if (candidate == null)
                {
                    continue;
                }

                var candidateScene = candidate.scene;
                if (!candidateScene.IsValid() || !EditorSceneManager.IsPreviewScene(candidateScene) || candidateScene.handle != handle)
                {
                    continue;
                }

                if (!scene.IsValid())
                {
                    scene = candidateScene;
                }

                if (candidate.name == RootName)
                {
                    root = candidate;
                }
                else if (candidate.name == CameraName)
                {
                    camera = candidate.GetComponent<Camera>();
                }
                else if (candidate.name == LightName)
                {
                    light = candidate.GetComponent<Light>();
                }
            }

            return scene.IsValid();
        }

        /// <summary>通过遍历预览场景里的克隆名找克隆对象（句柄 + 实例 id 双保险失败时的兜底）。</summary>
        public static GameObject FindCloneInScene(int sceneHandle)
        {
            var all = Resources.FindObjectsOfTypeAll<GameObject>();
            for (var i = 0; i < all.Length; i++)
            {
                var candidate = all[i];
                if (candidate == null || candidate.name == null || !candidate.name.EndsWith(CloneSuffix, StringComparison.Ordinal))
                {
                    continue;
                }

                var sc = candidate.scene;
                if (sc.IsValid() && EditorSceneManager.IsPreviewScene(sc) && (sceneHandle == 0 || sc.handle == sceneHandle))
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>找出所有名字为我们预览 RT 的残留 RenderTexture（Play 域退出后旧域创建的那些），用于恢复时清理。</summary>
        public static int DestroyStrayRenderTextures(RenderTexture keep)
        {
            var all = Resources.FindObjectsOfTypeAll<RenderTexture>();
            var destroyed = 0;
            for (var i = 0; i < all.Length; i++)
            {
                var texture = all[i];
                if (texture == null || ReferenceEquals(texture, keep) || texture.name != RenderTextureName)
                {
                    continue;
                }

                texture.Release();
                Object.DestroyImmediate(texture);
                destroyed++;
            }

            return destroyed;
        }

        /// <summary>
        /// 按克隆包围盒把预览相机框到克隆上（无渲染器时按 Transform 位置与固定半径）；克隆为空时回到默认视角。
        /// 支持包围盒超大的对象与仅 Transform 的空对象。
        /// </summary>
        public static void FrameClone(Camera camera, GameObject clone, Vector3 lookDirectionFromTarget)
        {
            if (camera == null)
            {
                return;
            }

            if (clone == null)
            {
                camera.transform.position = new Vector3(2.2f, 1.6f, -2.4f);
                camera.transform.LookAt(Vector3.zero);
                camera.nearClipPlane = 0.02f;
                camera.farClipPlane = 500f;
                return;
            }

            var hasBounds = false;
            var bounds = new Bounds(clone.transform.position, Vector3.zero);
            var renderers = clone.GetComponentsInChildren<Renderer>(true);
            for (var i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (renderer == null || !renderer.enabled)
                {
                    continue;
                }

                if (!hasBounds)
                {
                    bounds = renderer.bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }

            if (!hasBounds)
            {
                var colliders = clone.GetComponentsInChildren<Collider>(true);
                for (var i = 0; i < colliders.Length; i++)
                {
                    var collider = colliders[i];
                    if (collider == null || !collider.enabled)
                    {
                        continue;
                    }

                    if (!hasBounds)
                    {
                        bounds = collider.bounds;
                        hasBounds = true;
                    }
                    else
                    {
                        bounds.Encapsulate(collider.bounds);
                    }
                }
            }

            if (!hasBounds)
            {
                bounds = new Bounds(clone.transform.position + Vector3.up * 0.5f, Vector3.one);
            }

            if (bounds.size.sqrMagnitude < 1e-8f)
            {
                bounds = new Bounds(bounds.center, Vector3.one * 0.5f);
            }

            var radius = Mathf.Max(0.25f, bounds.extents.magnitude);
            var direction = lookDirectionFromTarget.sqrMagnitude < 1e-6f
                ? new Vector3(0.55f, 0.35f, -0.8f)
                : lookDirectionFromTarget.normalized;
            var halfFov = camera.fieldOfView * 0.5f * Mathf.Deg2Rad;
            var distance = radius / Mathf.Max(0.05f, Mathf.Sin(halfFov)) * 1.25f;
            var center = bounds.center;
            camera.transform.position = center - direction * distance;
            camera.transform.LookAt(center);
            camera.nearClipPlane = Mathf.Max(0.01f, distance - radius * 4f);
            camera.farClipPlane = Mathf.Max(100f, distance + radius * 8f);
        }

        /// <summary>为预览渲染视图创建/复用 RenderTexture；尺寸变化时重新创建并释放旧 RT。</summary>
        public static RenderTexture EnsureRenderTexture(RenderTexture current, int width, int height, ref int storedWidth, ref int storedHeight)
        {
            if (width < 16)
            {
                width = 16;
            }

            if (height < 16)
            {
                height = 16;
            }

            if (width > 1024)
            {
                width = 1024;
            }

            if (height > 1024)
            {
                height = 1024;
            }

            if (current != null && storedWidth == width && storedHeight == height)
            {
                return current;
            }

            if (current != null)
            {
                current.Release();
                Object.DestroyImmediate(current);
            }

            var texture = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
            {
                name = RenderTextureName,
                antiAliasing = 2,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.Create();
            storedWidth = width;
            storedHeight = height;
            return texture;
        }

        /// <summary>把相机渲染到给定 RT（不改动相机持久配置；空 RT 时跳过）。</summary>
        public static bool RenderCamera(Camera camera, RenderTexture target)
        {
            if (camera == null || target == null || !target.IsCreated())
            {
                return false;
            }

            try
            {
                camera.targetTexture = target;
                camera.Render();
                camera.targetTexture = null;
                return true;
            }
            catch (Exception exception)
            {
                camera.targetTexture = null;
                Debug.LogWarning("[ActPreviewScene] 预览渲染失败：" + exception.Message);
                return false;
            }
        }

        /// <summary>释放 RT。</summary>
        public static void DestroyRenderTexture(RenderTexture texture)
        {
            if (texture == null)
            {
                return;
            }

            texture.Release();
            Object.DestroyImmediate(texture);
        }
    }
}
