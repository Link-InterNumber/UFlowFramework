using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// Play 模式隔离预览宿主（运行时，不引用 UnityEditor）：在一个临时运行时场景里克隆源对象（或接管已存在的克隆），
    /// 在克隆上挂 <see cref="ActRunner"/> 并以真实运行时执行 Act；源对象、持久资产与工作场景从不被写入；释放时停止 Runner、
    /// 销毁克隆与临时场景。编辑器侧的「Play 模式预览」与 PlayMode 测试共用这一实现。
    /// Runtime host for isolated Play-mode preview: owns a transient runtime scene, a clone of the source, its ActRunner and
    /// an off-screen capture camera. The source, persistent assets and working scene are never written; Dispose stops the
    /// runner, destroys the clone and unloads the transient scene.
    /// </summary>
    /// <remarks>
    /// <para><b>隔离方式：</b>临时场景由 <see cref="SceneManager.CreateScene(string)"/> 在 Play 模式内动态创建（不落盘、不进 Build、
    /// 不加入工作场景）；克隆用 <see cref="UnityEngine.Object.Instantiate(GameObject, Transform, bool)"/> 直接实例化到该场景的
    /// 根节点下，源对象只被读取。Play 模式退出时 Unity 会自动销毁这类运行时场景。</para>
    /// <para><b>物理隔离：</b>Play 模式会同时加载工作场景的运行时副本；为避免克隆的碰撞体与工作场景对象（含源对象）互相碰撞，
    /// 启动时对克隆上的 Collider / Collider2D 与其它已加载场景里的全部碰撞体调用 <see cref="Physics.IgnoreCollision(Collider, Collider, bool)"/>
    /// / <see cref="Physics2D.IgnoreCollision(Collider2D, Collider2D, bool)"/>（成对、仅运行时状态，不改项目物理设置、不改工作对象）。
    /// 克隆仍在自己所在位置接受真实的力/冲量/重力/速度响应。</para>
    /// <para><b>加载器：</b>可注入调用方持有的 <see cref="IAssetLoader"/>（测试 fake / 宿主自定义），否则 Runner 通过
    /// <see cref="SetLoaderFactory"/> 使用 UFlow 默认加载器入口（<see cref="AssetUtils.SpawnLoader(string)"/>；未初始化池时
    /// 回退到真实 <see cref="ResourceAssetLoader"/>），并在会话结束时归还一次。</para>
    /// </remarks>
    [System.CLSCompliant(false)]
    public sealed class ActPreviewRuntimeHost : IDisposable
    {
        /// <summary>默认预览克隆名后缀，便于在 Hierarchy/诊断中辨识。</summary>
        public const string CloneSuffix = " (Act Preview Clone)";

        public const string RootName = "ActPreviewPlayRoot";
        public const string CameraName = "ActPreviewPlayCamera";
        public const string LightName = "ActPreviewPlayLight";

        // 记录由 SpawnDefaultLoader 在未初始化池时自建并 Init 的加载器：释放时直接 Deinit，不经过 AssetUtils 池。
        private static readonly Dictionary<IAssetLoader, bool> OwnedUnpooledLoaders = new Dictionary<IAssetLoader, bool>();
        private static int _sceneSerial;

        private Scene _scene;
        private GameObject _root;
        private GameObject _clone;
        private ActRunner _runner;
        private Camera _renderCamera;
        private Light _renderLight;
        private IAssetLoader _injectedLoader;
        private bool _disposed;
        private bool _succeeded;

        /// <summary>本次预览所在的临时运行时场景；未创建或已释放时无效。The transient runtime scene, or an invalid Scene.</summary>
        public Scene Scene => _scene;

        /// <summary>临时场景名。Name of the transient scene.</summary>
        public string SceneName { get; private set; }

        /// <summary>运行时克隆（<see cref="ActRunner"/> 所在对象）；释放后为 null。The runtime clone hosting the runner.</summary>
        public GameObject Clone => _clone;

        /// <summary>克隆上的真实 <see cref="ActRunner"/>（AutoUpdate=true）；未创建时为 null。</summary>
        public ActRunner Runner => _runner;

        /// <summary>用于把 Play 模式预览画面渲染到窗口预览视图的独立相机（默认禁用，只手动 Render 到 RT）。</summary>
        public Camera RenderCamera => _renderCamera;

        /// <summary>预览相机使用的方向光（属于临时场景，不触碰工作场景灯光）。</summary>
        public Light RenderLight => _renderLight;

        /// <summary>被克隆的源对象（只读，不被写入）。The source object; only read, never written.</summary>
        public GameObject Source { get; private set; }

        /// <summary>本次预览播放的 Act。The Act asset being previewed.</summary>
        public ActAsset Asset { get; private set; }

        /// <summary>克隆上的 Runner 是否已成功请求播放。Whether Play(asset) returned true.</summary>
        public bool Succeeded => _succeeded;

        /// <summary>是否已释放。Whether this host has been disposed.</summary>
        public bool IsDisposed => _disposed;

        private ActPreviewRuntimeHost()
        {
        }

        /// <summary>
        /// 在临时运行时场景中启动隔离预览：克隆 <paramref name="source"/>（或把 <paramref name="existingClone"/> 迁入临时场景），
        /// 在克隆上取/挂 <see cref="ActRunner"/>，注入加载器并调用 <see cref="ActRunner.Play(ActAsset)"/>。必须在 Play 模式内调用。
        /// </summary>
        /// <param name="source">源对象（场景对象或 Prefab 资产），只读；<paramref name="existingClone"/> 非 null 时可为 null。</param>
        /// <param name="asset">要真实执行的 Act。</param>
        /// <param name="existingClone">可选的已有克隆（编辑期预览克隆）；会被迁入临时场景并接管。</param>
        /// <param name="injectedLoader">可选的调用方持有加载器；非 null 时 Runner 借用它，不归还。</param>
        /// <param name="loaderFactory">可选的自有加载器创建入口；省略时使用 UFlow 默认入口。</param>
        /// <param name="loaderReleaser">可选的自有加载器归还入口；与 <paramref name="loaderFactory"/> 成对使用。</param>
        /// <param name="sceneName">临时场景名；省略时生成唯一名。</param>
        /// <param name="loop">预览是否循环。</param>
        /// <param name="speed">预览速度倍率。</param>
        public static ActPreviewRuntimeHost Start(GameObject source, ActAsset asset, GameObject existingClone = null,
            IAssetLoader injectedLoader = null, Func<IAssetLoader> loaderFactory = null, Action<IAssetLoader> loaderReleaser = null,
            string sceneName = null, bool loop = false, float speed = 1f)
        {
            var host = new ActPreviewRuntimeHost();
            host.Source = source;
            host.Asset = asset;
            host._injectedLoader = injectedLoader;
            if (sceneName == null)
            {
                sceneName = "Act Preview (Play) " + (++_sceneSerial);
            }

            host.SceneName = sceneName;
            host._scene = SceneManager.CreateScene(sceneName);
            host._root = new GameObject(RootName);
            SceneManager.MoveGameObjectToScene(host._root, host._scene);

            GameObject clone;
            if (existingClone != null)
            {
                clone = existingClone;
                if (clone.transform.parent != null)
                {
                    clone.transform.SetParent(null, true);
                }

                SceneManager.MoveGameObjectToScene(clone, host._scene);
            }
            else
            {
                if (source == null)
                {
                    throw new ArgumentNullException(nameof(source));
                }

                clone = UnityEngine.Object.Instantiate(source, host._root.transform, true);
                clone.name = source.name + CloneSuffix;
            }

            host._clone = clone;
            var runner = clone.GetComponent<ActRunner>();
            if (runner == null)
            {
                runner = clone.AddComponent<ActRunner>();
            }

            host._runner = runner;
            runner.AutoUpdate = true;
            runner.EditModePreviewGate = false;
            runner.Loop = loop;
            runner.Speed = speed;

            host.CreateRenderRig(clone);

            if (injectedLoader != null)
            {
                runner.SetAssetLoader(injectedLoader);
            }
            else if (loaderFactory != null && loaderReleaser != null)
            {
                runner.SetLoaderFactory(loaderFactory, loaderReleaser);
            }
            else
            {
                runner.SetLoaderFactory(SpawnDefaultLoader, ReleaseDefaultLoader);
            }

            IsolatePhysicsFromOtherScenes(host._scene, clone);
            host._succeeded = asset != null && runner.Play(asset);
            return host;
        }

        private void CreateRenderRig(GameObject clone)
        {
            var cameraObject = new GameObject(CameraName);
            SceneManager.MoveGameObjectToScene(cameraObject, _scene);
            _renderCamera = cameraObject.AddComponent<Camera>();
            _renderCamera.clearFlags = CameraClearFlags.SolidColor;
            _renderCamera.backgroundColor = new Color(0.075f, 0.085f, 0.105f, 1f);
            _renderCamera.fieldOfView = 35f;
            _renderCamera.nearClipPlane = 0.02f;
            _renderCamera.farClipPlane = 500f;
            _renderCamera.cullingMask = ~0;
            _renderCamera.allowHDR = false;
            _renderCamera.enabled = false; // 只由编辑器预览视图按需 Render 到 RenderTexture，不接管 Game 视图。

            var lightObject = new GameObject(LightName);
            SceneManager.MoveGameObjectToScene(lightObject, _scene);
            _renderLight = lightObject.AddComponent<Light>();
            _renderLight.type = LightType.Directional;
            _renderLight.intensity = 1.2f;
            _renderLight.transform.rotation = Quaternion.Euler(38f, -32f, 0f);

            FrameCamera();
        }

        /// <summary>把预览相机框到克隆的包围盒（克隆为空时回到默认视角）。</summary>
        public void FrameCamera()
        {
            if (_renderCamera == null)
            {
                return;
            }

            var clone = _clone;
            if (clone == null)
            {
                _renderCamera.transform.position = new Vector3(2.2f, 1.6f, -2.4f);
                _renderCamera.transform.LookAt(Vector3.zero);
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
                bounds = new Bounds(clone.transform.position + Vector3.up * 0.5f, Vector3.one);
            }

            if (bounds.size.sqrMagnitude < 1e-8f)
            {
                bounds = new Bounds(bounds.center, Vector3.one * 0.5f);
            }

            var radius = Mathf.Max(0.25f, bounds.extents.magnitude);
            var direction = new Vector3(0.55f, 0.35f, -0.8f).normalized;
            var halfFov = _renderCamera.fieldOfView * 0.5f * Mathf.Deg2Rad;
            var distance = radius / Mathf.Max(0.05f, Mathf.Sin(halfFov)) * 1.25f;
            var center = bounds.center;
            _renderCamera.transform.position = center - direction * distance;
            _renderCamera.transform.LookAt(center);
            _renderCamera.nearClipPlane = Mathf.Max(0.01f, distance - radius * 4f);
            _renderCamera.farClipPlane = Mathf.Max(100f, distance + radius * 8f);
        }

        /// <summary>
        /// 让 Play 模式下的预览相机只渲染克隆：把克隆及其全部子对象放到 <paramref name="layer"/>，并把预览相机 cullingMask
        /// 设为该层。用于编辑器在 Play 模式中把隔离运行时画面渲染进窗口预览视图（此时 EditorSceneManager 的预览场景剔除掩码不生效）。
        /// </summary>
        public void ApplyRenderLayer(int layer)
        {
            if (layer < 0 || layer > 31)
            {
                return;
            }

            var clone = _clone;
            if (clone != null)
            {
                var transforms = clone.GetComponentsInChildren<Transform>(true);
                for (var i = 0; i < transforms.Length; i++)
                {
                    if (transforms[i] != null)
                    {
                        transforms[i].gameObject.layer = layer;
                    }
                }
            }

            if (_renderCamera != null)
            {
                _renderCamera.cullingMask = 1 << layer;
            }
        }

        /// <summary>当前预览状态（Runner 的描述性状态；空 Act 播完回 Idle，已释放后回 Idle）。</summary>
        public ActRunnerState RunnerState => _disposed || _runner == null ? ActRunnerState.Idle : _runner.State;

        /// <summary>当前预览时间（秒）。Current playback time of the isolated preview.</summary>
        public float CurrentTime => _disposed || _runner == null ? 0f : _runner.CurrentTime;

        /// <summary>是否仍在运行（未释放且 Runner 存活）。Whether the host is still alive.</summary>
        public bool IsAlive => !_disposed && _runner != null && _clone != null;

        /// <summary>
        /// 对克隆的碰撞体与其它已加载场景（工作场景运行时副本等）的所有碰撞体调用成对 IgnoreCollision，避免预览克隆与工作场景对象
        /// 互相碰撞（不写任何对象字段、不改项目层碰撞矩阵）。克隆自身的受力/重力/速度响应保持真实。
        /// </summary>
        public static int IsolatePhysicsFromOtherScenes(Scene previewScene, GameObject clone)
        {
            if (clone == null)
            {
                return 0;
            }

            var others = new List<GameObject>();
            var sceneCount = SceneManager.sceneCount;
            for (var i = 0; i < sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.IsValid() || !scene.isLoaded || scene == previewScene)
                {
                    continue;
                }

                var roots = scene.GetRootGameObjects();
                for (var r = 0; r < roots.Length; r++)
                {
                    if (roots[r] != null)
                    {
                        others.Add(roots[r]);
                    }
                }
            }

            var ignored = 0;
            var cloneColliders3D = clone.GetComponentsInChildren<Collider>(true);
            if (cloneColliders3D.Length > 0)
            {
                for (var o = 0; o < others.Count; o++)
                {
                    var otherColliders = others[o].GetComponentsInChildren<Collider>(true);
                    for (var c = 0; c < cloneColliders3D.Length; c++)
                    {
                        for (var oc = 0; oc < otherColliders.Length; oc++)
                        {
                            if (cloneColliders3D[c] == null || otherColliders[oc] == null)
                            {
                                continue;
                            }

                            Physics.IgnoreCollision(cloneColliders3D[c], otherColliders[oc], true);
                            ignored++;
                        }
                    }
                }
            }

            var cloneColliders2D = clone.GetComponentsInChildren<Collider2D>(true);
            if (cloneColliders2D.Length > 0)
            {
                for (var o = 0; o < others.Count; o++)
                {
                    var otherColliders = others[o].GetComponentsInChildren<Collider2D>(true);
                    for (var c = 0; c < cloneColliders2D.Length; c++)
                    {
                        for (var oc = 0; oc < otherColliders.Length; oc++)
                        {
                            if (cloneColliders2D[c] == null || otherColliders[oc] == null)
                            {
                                continue;
                            }

                            Physics2D.IgnoreCollision(cloneColliders2D[c], otherColliders[oc], true);
                            ignored++;
                        }
                    }
                }
            }

            return ignored;
        }

        /// <summary>
        /// 默认预览加载器入口：优先使用 UFlow 的 <see cref="AssetUtils.SpawnLoader(string)"/>（若宿主已初始化加载器池则复用其池/Addressables
        /// 加载器），未初始化池时回退到真实的 <see cref="ResourceAssetLoader"/>。返回的加载器由 <see cref="ReleaseDefaultLoader"/> 归还一次。
        /// </summary>
        public static IAssetLoader SpawnDefaultLoader()
        {
            var loader = AssetUtils.SpawnLoader("ActPreview");
            if (loader == null)
            {
                loader = new ResourceAssetLoader();
            }

            var unpooled = !loader.spawned;
            if (unpooled)
            {
                loader.Init();
            }

            OwnedUnpooledLoaders[loader] = unpooled;
            return loader;
        }

        /// <summary>归还 <see cref="SpawnDefaultLoader"/> 创建的加载器：未初始化池时的自建加载器直接 Deinit；池内加载器交还池。</summary>
        public static void ReleaseDefaultLoader(IAssetLoader loader)
        {
            if (loader == null)
            {
                return;
            }

            var unpooled = OwnedUnpooledLoaders.TryGetValue(loader, out var flag) && flag;
            OwnedUnpooledLoaders.Remove(loader);
            if (unpooled)
            {
                loader.Deinit();
                return;
            }

            AssetUtils.DeSpawnLoader(loader);
        }

        /// <summary>停止 Runner 并清理克隆与临时场景；幂等。若预览在临时场景被 Unity 销毁后调用，只清引用不报错。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            var runner = _runner;
            _runner = null;
            if (runner != null)
            {
                try
                {
                    runner.Dispose();
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                }
            }

            var clone = _clone;
            _clone = null;
            if (clone != null)
            {
                DestroyObject(clone);
            }

            var root = _root;
            _root = null;
            if (root != null)
            {
                DestroyObject(root);
            }

            var camera = _renderCamera;
            _renderCamera = null;
            if (camera != null)
            {
                DestroyObject(camera.gameObject);
            }

            var light = _renderLight;
            _renderLight = null;
            if (light != null)
            {
                DestroyObject(light.gameObject);
            }

            var scene = _scene;
            _scene = default(Scene);
            if (scene.IsValid() && scene.isLoaded)
            {
                try
                {
                    var operation = SceneManager.UnloadSceneAsync(scene);
                    if (operation == null)
                    {
                        Debug.LogWarning("[ActPreviewRuntimeHost] 卸载临时预览场景失败（没有返回异步操作）：" + SceneName);
                    }
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                }
            }

            Source = null;
            Asset = null;
            _injectedLoader = null;
            _succeeded = false;
        }

        private static void DestroyObject(UnityEngine.Object target)
        {
            if (target == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(target);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(target);
            }
        }
    }
}
