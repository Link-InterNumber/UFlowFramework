using System;
using System.Globalization;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 「特效 / 特效 Prefab」节点的自定义属性面板绘制器：Prefab 资源选择器（<see cref="ObjectField"/>）+ 可手填/清空的
    /// <c>prefab.assetPath</c>（<see cref="TextField"/>）+ <c>speedMultiplier</c> 绑定字段（<see cref="PropertyField"/>，
    /// 经 <see cref="SerializedProperty"/> 写入并进入 Undo）；只读显示 Prefab 内全部 ParticleSystem 的自然时长
    /// D = max(duration + max(startDelay)) 与当前有效 <c>simulationSpeed = speedMultiplier × D / length</c>。
    /// 由 <see cref="ActNodeInspectorRegistry"/> 为运行时特效节点内置登记。
    /// </summary>
    public sealed class ActVfxInspector : IActNodeCustomInspector
    {
        /// <summary>为选中节点创建属性面板内容。Creates the inspector body for a VFX prefab node.</summary>
        public VisualElement CreateInspector(ActNodeInspectorContext context)
        {
            return CreateEditor(context).Root;
        }

        /// <summary>创建一次属性面板编辑会话（每次重建属性面板调用一次）。Creates a per-rebuild editor session.</summary>
        public ActVfxInspectorEditor CreateEditor(ActNodeInspectorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            return new ActVfxInspectorEditor(context);
        }
    }

    /// <summary>特效节点属性面板的根元素：实现 <see cref="IActNodeInspectorRefresh"/> 供窗口在公共区时间编辑后刷新派生显示。</summary>
    public sealed class ActVfxInspectorRoot : VisualElement, IActNodeInspectorRefresh
    {
        internal Action DerivedRefresh;

        /// <inheritdoc />
        public void RefreshDerived()
        {
            DerivedRefresh?.Invoke();
        }
    }

    /// <summary>
    /// 特效 Prefab 属性面板的一次编辑会话：Prefab 选择/手填/清除、speedMultiplier、自然时长 D 与有效 simulationSpeed
    /// 只读显示；全部写入走 SerializedProperty/PropertyField → Undo，不会改写 length（拉伸通过改变 length 生效）。
    /// </summary>
    public sealed class ActVfxInspectorEditor
    {
        private const string InspectorName = "ActVfxInspector";

        private static readonly Color MutedColor = new Color(0.62f, 0.67f, 0.74f, 1f);
        private static readonly Color DangerColor = new Color(1f, 0.46f, 0.42f, 1f);
        private static readonly Color WarningColor = new Color(1f, 0.76f, 0.36f, 1f);
        private static readonly Color SuccessColor = new Color(0.55f, 0.85f, 0.62f, 1f);

        private readonly ActNodeInspectorContext _context;
        private readonly SerializedObject _serialized;
        private readonly string _nodePath;
        private readonly ActVfxInspectorRoot _root;

        private ObjectField _prefabPicker;
        private TextField _prefabPathField;
        private Button _clearPrefabButton;
        private Label _prefabInfo;
        private PropertyField _speedField;
        private Label _rateInfo;
        private Label _errorLabel;

        private bool _suppressEvents;
        private string _cachedPrefabPath;
        private GameObject _cachedPrefab;
        private bool _prefabLookupDirty = true;

        internal ActVfxInspectorEditor(ActNodeInspectorContext context)
        {
            _context = context;
            _serialized = context.SerializedObject;
            _nodePath = context.NodeProperty.propertyPath;
            _root = new ActVfxInspectorRoot { name = InspectorName };
            _root.style.flexDirection = FlexDirection.Column;
            _root.style.flexShrink = 0f;
            _root.DerivedRefresh = RefreshDerived;

            Build();
            RefreshFromSerialized(true);
        }

        /// <summary>本次编辑会话的根元素（注入属性面板的“节点字段”区）。Root element injected into the inspector.</summary>
        public VisualElement Root => _root;

        /// <summary>当前解析到的特效 Prefab（按路径经 AssetDatabase 查找；未找到为 null）。Currently resolved prefab, or null.</summary>
        public GameObject Prefab => ResolvePrefab();

        /// <summary>Prefab 自然时长 D（秒）= max(duration + max(startDelay))；无粒子系统或资产未知时为 0。</summary>
        public float NaturalDuration { get; private set; }

        /// <summary>Prefab 内 ParticleSystem 数量（含未激活子对象）。ParticleSystem count including inactive children.</summary>
        public int ParticleSystemCount { get; private set; }

        /// <summary>当前有效 simulationSpeed = speedMultiplier × D / length（无效/未知时 0）。Last computed rate.</summary>
        public float EffectiveRate { get; private set; }

        // ------------------------------------------------------------------ 构建

        private void Build()
        {
            AddSectionTitle(_root, "特效 Prefab（GameObject）");

            _prefabPicker = new ObjectField("Prefab 资源选择")
            {
                name = "ActVfxPrefabPicker",
                objectType = typeof(GameObject),
                allowSceneObjects = false,
                tooltip = "选择工程里的特效 Prefab 资产（GameObject）：把其资产路径写入 prefab.assetPath（经 SerializedProperty，Undo 生效）。"
            };
            _prefabPicker.style.marginLeft = 0f;
            _prefabPicker.style.marginRight = 0f;
            _prefabPicker.style.marginTop = 0f;
            _prefabPicker.style.marginBottom = 2f;
            _prefabPicker.RegisterValueChangedCallback(evt => OnPickerChanged(evt.newValue as GameObject));
            _root.Add(_prefabPicker);

            var pathRow = new VisualElement();
            pathRow.style.flexDirection = FlexDirection.Row;
            pathRow.style.alignItems = Align.FlexEnd;
            pathRow.style.marginTop = 0f;
            pathRow.style.marginBottom = 2f;

            var pathColumn = new VisualElement();
            pathColumn.style.flexGrow = 1f;
            pathColumn.style.flexShrink = 1f;
            pathColumn.style.minWidth = 0f;
            var pathCaption = new Label("prefab 路径（assetPath，可手填）");
            pathCaption.style.fontSize = 10f;
            pathCaption.style.color = MutedColor;
            pathCaption.style.marginBottom = 2f;
            pathCaption.style.marginLeft = 2f;
            pathColumn.Add(pathCaption);
            _prefabPathField = new TextField
            {
                name = "ActVfxPrefabPathField",
                isDelayed = true,
                tooltip = "AssetPath<GameObject>.assetPath：手动输入工程内特效 Prefab 资产路径；回车或失焦提交，Undo 生效。也可用上方选择器。"
            };
            _prefabPathField.label = string.Empty;
            _prefabPathField.style.marginLeft = 0f;
            _prefabPathField.style.marginRight = 0f;
            _prefabPathField.style.marginTop = 0f;
            _prefabPathField.style.marginBottom = 0f;
            _prefabPathField.style.fontSize = 10.5f;
            _prefabPathField.RegisterValueChangedCallback(evt => OnPathFieldChanged(evt.newValue));
            pathColumn.Add(_prefabPathField);
            pathRow.Add(pathColumn);

            _clearPrefabButton = new Button(() => ClearPrefab()) { text = "清除", name = "ActVfxClearPrefabButton", tooltip = "清空 prefab 路径（可撤销）" };
            StyleSmallButton(_clearPrefabButton);
            _clearPrefabButton.style.marginLeft = 4f;
            pathRow.Add(_clearPrefabButton);
            _root.Add(pathRow);

            _prefabInfo = new Label();
            _prefabInfo.name = "ActVfxPrefabInfo";
            _prefabInfo.style.fontSize = 10.5f;
            _prefabInfo.style.color = MutedColor;
            _prefabInfo.style.whiteSpace = WhiteSpace.Normal;
            _prefabInfo.style.marginTop = 2f;
            _prefabInfo.style.marginBottom = 6f;
            _root.Add(_prefabInfo);

            AddSectionTitle(_root, "播放设置（SerializedProperty / Undo）");
            _speedField = AddBoundField(_root, "speedMultiplier", "速度倍率（speedMultiplier，默认 1，须为正的有限数值）", "ActVfxSpeedField");

            AddSectionTitle(_root, "自然时长与有效粒子倍率");
            _rateInfo = new Label();
            _rateInfo.name = "ActVfxRateInfo";
            _rateInfo.style.fontSize = 10.5f;
            _rateInfo.style.color = MutedColor;
            _rateInfo.style.whiteSpace = WhiteSpace.Normal;
            _rateInfo.style.marginTop = 0f;
            _rateInfo.style.marginBottom = 4f;
            _root.Add(_rateInfo);

            _errorLabel = new Label();
            _errorLabel.name = "ActVfxInspectorError";
            _errorLabel.style.fontSize = 10f;
            _errorLabel.style.color = DangerColor;
            _errorLabel.style.whiteSpace = WhiteSpace.Normal;
            _errorLabel.style.marginTop = 2f;
            _errorLabel.style.marginBottom = 4f;
            _errorLabel.style.display = DisplayStyle.None;
            _root.Add(_errorLabel);

            var hint = new Label("时长拉伸：simulationSpeed = speedMultiplier × 自然时长 D / 节点时长 length。同一 Prefab 下 length 2s → D/2、" +
                                 "length 4s → D/4（拉长变慢、压短变快）；修改 length 或 speedMultiplier 后下一次求值/新会话立即重算，不缓存旧倍率。" +
                                 "进入区间时把 Prefab 实例化到目标处（父级目标 Transform），退出/Stop/重播/销毁时销毁实例且不改源 Prefab；" +
                                 "没有 ParticleSystem 的 Prefab 原样实例化并给 Warning。只校验并标「需 Play 模式预览」，仅 Play 模式执行。");
            hint.name = "ActVfxHint";
            hint.style.fontSize = 9.5f;
            hint.style.color = MutedColor;
            hint.style.whiteSpace = WhiteSpace.Normal;
            hint.style.marginTop = 4f;
            hint.style.marginBottom = 2f;
            _root.Add(hint);
        }

        private PropertyField AddBoundField(VisualElement parent, string fieldName, string label, string elementName)
        {
            var relative = Find(fieldName);
            if (relative == null)
            {
                var missing = new Label("缺少序列化字段：" + fieldName);
                missing.style.fontSize = 10f;
                missing.style.color = DangerColor;
                parent.Add(missing);
                return null;
            }

            var field = new PropertyField(relative, label) { name = elementName };
            field.style.marginLeft = 0f;
            field.style.marginRight = 0f;
            field.style.marginTop = 2f;
            field.style.marginBottom = 4f;
            BindingExtensions.BindProperty(field, relative);
            parent.Add(field);
            return field;
        }

        private static void AddSectionTitle(VisualElement parent, string text)
        {
            var title = new Label(text);
            title.style.fontSize = 10.5f;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.color = MutedColor;
            title.style.letterSpacing = 0.5f;
            title.style.marginTop = 2f;
            title.style.marginBottom = 4f;
            parent.Add(title);
        }

        private static void StyleSmallButton(Button button)
        {
            button.style.fontSize = 10f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 0f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 0f;
            button.style.paddingLeft = 6f;
            button.style.paddingRight = 6f;
            button.style.paddingTop = 2f;
            button.style.paddingBottom = 2f;
        }

        // ------------------------------------------------------------------ 序列化读写

        private SerializedProperty NodeProp()
        {
            _serialized.Update();
            return _serialized.FindProperty(_nodePath);
        }

        private SerializedProperty Find(string fieldName)
        {
            var node = NodeProp();
            return node == null ? null : node.FindPropertyRelative(fieldName);
        }

        private string ReadPath()
        {
            var prefab = Find("prefab");
            var path = prefab == null ? null : prefab.FindPropertyRelative("assetPath");
            return path == null ? string.Empty : (path.stringValue ?? string.Empty);
        }

        private float ReadFloat(string fieldName, float fallback)
        {
            var property = Find(fieldName);
            return property == null ? fallback : property.floatValue;
        }

        private void NotifyPropertyChanged()
        {
            var node = NodeProp();
            if (node == null)
            {
                return;
            }

            using (var evt = SerializedPropertyChangeEvent.GetPooled(node))
            {
                evt.target = _root;
                _root.SendEvent(evt);
            }
        }

        private void MarkDirty()
        {
            if (_serialized.targetObject != null)
            {
                EditorUtility.SetDirty(_serialized.targetObject);
            }
        }

        // ------------------------------------------------------------------ 选择器 / 手填（公开操作，UI 与测试共用）

        /// <summary>
        /// 把 prefab 路径写入 <c>prefab.assetPath</c>（经 SerializedProperty → Undo）。null/空白写为空串。
        /// 只写 prefab，不修改 length/speedMultiplier。返回是否产生了写回。
        /// </summary>
        public bool SetPrefabPath(string path)
        {
            var normalized = (path ?? string.Empty).Trim();
            var node = NodeProp();
            var prefabProperty = node == null ? null : node.FindPropertyRelative("prefab");
            var pathProperty = prefabProperty == null ? null : prefabProperty.FindPropertyRelative("assetPath");
            if (pathProperty == null)
            {
                ShowError("找不到序列化字段 prefab.assetPath。");
                return false;
            }

            if (string.Equals(pathProperty.stringValue ?? string.Empty, normalized, StringComparison.Ordinal))
            {
                RefreshFromSerialized(true);
                return false;
            }

            pathProperty.stringValue = normalized;
            var applied = _serialized.ApplyModifiedProperties();
            MarkDirty();
            _prefabLookupDirty = true;
            RefreshFromSerialized(true);
            NotifyPropertyChanged();
            return applied;
        }

        /// <summary>用选择的 Prefab 资产设置 prefab 路径（null 等同清空）。返回是否产生写回。</summary>
        public bool SelectPrefab(GameObject prefab)
        {
            if (prefab == null)
            {
                return SetPrefabPath(string.Empty);
            }

            var assetPath = AssetDatabase.GetAssetPath(prefab);
            if (string.IsNullOrEmpty(assetPath))
            {
                ShowError("所选对象不是工程资产（没有资产路径），无法写入 AssetPath；请选择 Project 中的 Prefab 资产。");
                return false;
            }

            return SetPrefabPath(assetPath);
        }

        /// <summary>清空 prefab 路径（可撤销）。只写 prefab.assetPath，不动 length/speedMultiplier。</summary>
        public bool ClearPrefab()
        {
            return SetPrefabPath(string.Empty);
        }

        // ------------------------------------------------------------------ 事件

        private void OnPickerChanged(GameObject prefab)
        {
            if (_suppressEvents)
            {
                return;
            }

            SelectPrefab(prefab);
        }

        private void OnPathFieldChanged(string value)
        {
            if (_suppressEvents)
            {
                return;
            }

            SetPrefabPath(value);
        }

        private void ShowError(string message)
        {
            if (_errorLabel == null)
            {
                return;
            }

            _errorLabel.text = "✗ " + message;
            _errorLabel.style.display = DisplayStyle.Flex;
        }

        private void ClearError()
        {
            if (_errorLabel == null)
            {
                return;
            }

            _errorLabel.text = string.Empty;
            _errorLabel.style.display = DisplayStyle.None;
        }

        // ------------------------------------------------------------------ 刷新

        /// <summary>
        /// 从当前序列化值刷新全部只读显示与控件（不写资产、不发序列化事件）。供构造、字段改动与窗口的公共区时间编辑后调用。
        /// 每次都会按当前 length / speedMultiplier 重新计算有效倍率（不缓存旧倍率）。
        /// </summary>
        public void RefreshFromSerialized(bool refreshPrefabLookup)
        {
            var path = ReadPath();
            if (refreshPrefabLookup || !string.Equals(path, _cachedPrefabPath, StringComparison.Ordinal))
            {
                _cachedPrefabPath = path;
                _prefabLookupDirty = true;
            }

            if (_prefabLookupDirty)
            {
                _prefabLookupDirty = false;
                _cachedPrefab = string.IsNullOrWhiteSpace(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path.Trim());
            }

            var prefab = _cachedPrefab;
            ParticleSystemCount = 0;
            NaturalDuration = 0f;
            if (prefab != null)
            {
                NaturalDuration = ActVfxDuration.ComputeNaturalDuration(prefab, out var count);
                ParticleSystemCount = count;
            }

            var length = ReadFloat("length", 0f);
            var speed = ReadFloat("speedMultiplier", 1f);
            var speedValid = speed > 0f && !float.IsInfinity(speed);
            EffectiveRate = ActNodeCompileContext.ComputePlaybackRate(NaturalDuration, length, speed);

            _suppressEvents = true;
            try
            {
                if (_prefabPicker != null && _prefabPicker.value != prefab)
                {
                    _prefabPicker.SetValueWithoutNotify(prefab);
                }

                if (_prefabPathField != null && !string.Equals(_prefabPathField.value, path, StringComparison.Ordinal))
                {
                    _prefabPathField.SetValueWithoutNotify(path);
                }
            }
            finally
            {
                _suppressEvents = false;
            }

            if (_prefabInfo != null)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    _prefabInfo.text = "未指定特效 Prefab：prefab 路径为空（校验 Error，无法播放）。自然时长 D：未知；请选择 Prefab 或手填 assetPath。";
                    _prefabInfo.style.color = DangerColor;
                    _prefabInfo.tooltip = string.Empty;
                }
                else if (prefab == null)
                {
                    _prefabInfo.text = "⚠ 当前工程找不到 Prefab 资产：" + path.Trim() +
                                       "。播放准备时经 IAssetLoader 加载会失败并进入 Error。自然时长 D：未知。";
                    _prefabInfo.style.color = WarningColor;
                    _prefabInfo.tooltip = path.Trim();
                }
                else if (ParticleSystemCount == 0)
                {
                    _prefabInfo.text = "⚠ Prefab 内没有 ParticleSystem：将原样实例化，不调整播放速度；播放准备时给出 Warning（不阻塞），自然时长 D = 0。";
                    _prefabInfo.style.color = WarningColor;
                    _prefabInfo.tooltip = AssetDatabase.GetAssetPath(prefab);
                }
                else
                {
                    _prefabInfo.text = "自然时长 D = max(main.duration + max(main.startDelay)) = " + F(NaturalDuration) + " s（" +
                                       ParticleSystemCount + " 个 ParticleSystem）";
                    _prefabInfo.style.color = SuccessColor;
                    _prefabInfo.tooltip = AssetDatabase.GetAssetPath(prefab);
                }
            }

            if (_rateInfo != null)
            {
                if (!speedValid)
                {
                    _rateInfo.text = "✗ speedMultiplier 必须为正的有限数值（当前 " + F(speed) + "）：校验 Error，无法播放。";
                    _rateInfo.style.color = DangerColor;
                }
                else if (string.IsNullOrWhiteSpace(path))
                {
                    _rateInfo.text = "节点时长 L = " + F(length) + " s；选定特效 Prefab 后显示自然时长 D 与有效 simulationSpeed（speedMultiplier × D / length）。";
                    _rateInfo.style.color = MutedColor;
                }
                else if (prefab == null)
                {
                    _rateInfo.text = "节点时长 L = " + F(length) + " s；speedMultiplier = " + F(speed) + "；Prefab 资产未知，无法计算有效 simulationSpeed。";
                    _rateInfo.style.color = MutedColor;
                }
                else if (ParticleSystemCount == 0)
                {
                    _rateInfo.text = "节点时长 L = " + F(length) + " s · speedMultiplier = " + F(speed) +
                                     " · Prefab 无 ParticleSystem → 不设置 simulationSpeed（原样实例化，不拉伸）。";
                    _rateInfo.style.color = WarningColor;
                }
                else if (!(NaturalDuration > 0f))
                {
                    _rateInfo.text = "节点时长 L = " + F(length) + " s · speedMultiplier = " + F(speed) +
                                     " · 自然时长 D = 0 s → simulationSpeed = 0（非阻塞 Warning；粒子不会推进）。";
                    _rateInfo.style.color = WarningColor;
                }
                else
                {
                    _rateInfo.text = "节点时长 L = " + F(length) + " s · speedMultiplier = " + F(speed) + " · 自然时长 D = " +
                                     F(NaturalDuration) + " s → 有效 simulationSpeed = " + F(EffectiveRate) + "（= speedMultiplier × D / length）";
                    _rateInfo.style.color = SuccessColor;
                }

                _rateInfo.tooltip = "有效 simulationSpeed = speedMultiplier × D / length；每次读当前 length，不缓存旧倍率。length 2s vs 4s 时倍率为 2:1（同一 Prefab）。";
            }

            ClearError();
        }

        private GameObject ResolvePrefab()
        {
            var path = ReadPath();
            if (string.IsNullOrWhiteSpace(path))
            {
                _cachedPrefabPath = string.Empty;
                _cachedPrefab = null;
                _prefabLookupDirty = false;
                return null;
            }

            if (!string.Equals(path, _cachedPrefabPath, StringComparison.Ordinal))
            {
                _cachedPrefabPath = path;
                _prefabLookupDirty = true;
            }

            if (_prefabLookupDirty)
            {
                _prefabLookupDirty = false;
                _cachedPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(path.Trim());
            }

            return _cachedPrefab;
        }

        /// <summary>窗口在公共区 start/length 或其它字段编辑后调用：从序列化值重算只读显示（不写资产）。</summary>
        public void RefreshDerived()
        {
            RefreshFromSerialized(false);
        }

        private static string F(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
