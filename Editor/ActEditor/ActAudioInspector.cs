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
    /// 「音频 / 音效」节点的自定义属性面板绘制器：AudioClip 资源选择器（<see cref="ObjectField"/>）+ 可手填/清空的
    /// <c>clip.assetPath</c>（<see cref="TextField"/>）+ <c>volume</c> / <c>loop</c> 绑定字段（<see cref="PropertyField"/>，
    /// 经 <see cref="SerializedProperty"/> 写入并进入 Undo）；只读显示 clip 自然时长（仅用于显示，不参与时长拉伸）与
    /// 当前生效音量（越界钳制提示）。由 <see cref="ActNodeInspectorRegistry"/> 为运行时音效节点内置登记。
    /// </summary>
    public sealed class ActAudioInspector : IActNodeCustomInspector
    {
        /// <summary>为选中节点创建属性面板内容。Creates the inspector body for an audio clip node.</summary>
        public VisualElement CreateInspector(ActNodeInspectorContext context)
        {
            return CreateEditor(context).Root;
        }

        /// <summary>创建一次属性面板编辑会话（每次重建属性面板调用一次）。Creates a per-rebuild editor session.</summary>
        public ActAudioInspectorEditor CreateEditor(ActNodeInspectorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            return new ActAudioInspectorEditor(context);
        }
    }

    /// <summary>音效节点属性面板的根元素：实现 <see cref="IActNodeInspectorRefresh"/> 供窗口在公共区时间编辑后刷新派生显示。</summary>
    public sealed class ActAudioInspectorRoot : VisualElement, IActNodeInspectorRefresh
    {
        internal Action DerivedRefresh;

        /// <inheritdoc />
        public void RefreshDerived()
        {
            DerivedRefresh?.Invoke();
        }
    }

    /// <summary>
    /// 音效属性面板的一次编辑会话：clip 选择/手填/清除、volume、loop、自然时长与生效音量只读显示；全部写入走
    /// SerializedProperty/PropertyField → Undo，不会触碰 length（音效不做时长拉伸）。
    /// </summary>
    public sealed class ActAudioInspectorEditor
    {
        private const string InspectorName = "ActAudioInspector";

        private static readonly Color MutedColor = new Color(0.62f, 0.67f, 0.74f, 1f);
        private static readonly Color DangerColor = new Color(1f, 0.46f, 0.42f, 1f);
        private static readonly Color WarningColor = new Color(1f, 0.76f, 0.36f, 1f);
        private static readonly Color SuccessColor = new Color(0.55f, 0.85f, 0.62f, 1f);

        private readonly ActNodeInspectorContext _context;
        private readonly SerializedObject _serialized;
        private readonly string _nodePath;
        private readonly ActAudioInspectorRoot _root;

        private ObjectField _clipPicker;
        private TextField _clipPathField;
        private Button _clearClipButton;
        private Label _clipInfo;
        private PropertyField _volumeField;
        private PropertyField _loopField;
        private Label _rateInfo;
        private Label _errorLabel;

        private bool _suppressEvents;
        private string _cachedClipPath;
        private AudioClip _cachedClip;
        private bool _clipLookupDirty = true;

        internal ActAudioInspectorEditor(ActNodeInspectorContext context)
        {
            _context = context;
            _serialized = context.SerializedObject;
            _nodePath = context.NodeProperty.propertyPath;
            _root = new ActAudioInspectorRoot { name = InspectorName };
            _root.style.flexDirection = FlexDirection.Column;
            _root.style.flexShrink = 0f;
            _root.DerivedRefresh = RefreshDerived;

            Build();
            RefreshFromSerialized(true);
        }

        /// <summary>本次编辑会话的根元素（注入属性面板的“节点字段”区）。Root element injected into the inspector.</summary>
        public VisualElement Root => _root;

        /// <summary>当前解析到的音频片段（按路径经 AssetDatabase 查找；未找到为 null）。Currently resolved clip, or null.</summary>
        public AudioClip Clip => ResolveClip();

        /// <summary>自然时长（秒）= <c>clip.length</c>；未指定/找不到资产时为 0。仅用于显示，不参与时长拉伸。</summary>
        public float NaturalDuration { get; private set; }

        /// <summary>当前生效音量 = clamp(volume, 0, 1)（NaN → 0）。Effective volume used at runtime.</summary>
        public float EffectiveVolume { get; private set; }

        // ------------------------------------------------------------------ 构建

        private void Build()
        {
            AddSectionTitle(_root, "音效片段（AudioClip）");

            _clipPicker = new ObjectField("AudioClip 资源选择")
            {
                name = "ActAudioClipPicker",
                objectType = typeof(AudioClip),
                allowSceneObjects = false,
                tooltip = "选择工程里的 AudioClip 资产：把其资产路径写入 clip.assetPath（经 SerializedProperty，Undo 生效）。"
            };
            _clipPicker.style.marginLeft = 0f;
            _clipPicker.style.marginRight = 0f;
            _clipPicker.style.marginTop = 0f;
            _clipPicker.style.marginBottom = 2f;
            _clipPicker.RegisterValueChangedCallback(evt => OnPickerChanged(evt.newValue as AudioClip));
            _root.Add(_clipPicker);

            var pathRow = new VisualElement();
            pathRow.style.flexDirection = FlexDirection.Row;
            pathRow.style.alignItems = Align.FlexEnd;
            pathRow.style.marginTop = 0f;
            pathRow.style.marginBottom = 2f;

            var pathColumn = new VisualElement();
            pathColumn.style.flexGrow = 1f;
            pathColumn.style.flexShrink = 1f;
            pathColumn.style.minWidth = 0f;
            var pathCaption = new Label("clip 路径（assetPath，可手填）");
            pathCaption.style.fontSize = 10f;
            pathCaption.style.color = MutedColor;
            pathCaption.style.marginBottom = 2f;
            pathCaption.style.marginLeft = 2f;
            pathColumn.Add(pathCaption);
            _clipPathField = new TextField
            {
                name = "ActAudioClipPathField",
                isDelayed = true,
                tooltip = "AssetPath<AudioClip>.assetPath：手动输入工程内 AudioClip 资产路径；回车或失焦提交，Undo 生效。也可用上方选择器。"
            };
            _clipPathField.label = string.Empty;
            _clipPathField.style.marginLeft = 0f;
            _clipPathField.style.marginRight = 0f;
            _clipPathField.style.marginTop = 0f;
            _clipPathField.style.marginBottom = 0f;
            _clipPathField.style.fontSize = 10.5f;
            _clipPathField.RegisterValueChangedCallback(evt => OnPathFieldChanged(evt.newValue));
            pathColumn.Add(_clipPathField);
            pathRow.Add(pathColumn);

            _clearClipButton = new Button(() => ClearClip()) { text = "清除", name = "ActAudioClearClipButton", tooltip = "清空 clip 路径（可撤销）" };
            StyleSmallButton(_clearClipButton);
            _clearClipButton.style.marginLeft = 4f;
            pathRow.Add(_clearClipButton);
            _root.Add(pathRow);

            _clipInfo = new Label();
            _clipInfo.name = "ActAudioClipInfo";
            _clipInfo.style.fontSize = 10.5f;
            _clipInfo.style.color = MutedColor;
            _clipInfo.style.whiteSpace = WhiteSpace.Normal;
            _clipInfo.style.marginTop = 2f;
            _clipInfo.style.marginBottom = 6f;
            _root.Add(_clipInfo);

            AddSectionTitle(_root, "播放设置（SerializedProperty / Undo）");
            _volumeField = AddBoundField(_root, "volume", "音量（volume，0..1；越界钳制并 Warning）", "ActAudioVolumeField");
            _loopField = AddBoundField(_root, "loop", "循环（loop：交给 AudioSource.loop）", "ActAudioLoopField");

            AddSectionTitle(_root, "自然时长与生效音量");
            _rateInfo = new Label();
            _rateInfo.name = "ActAudioRateInfo";
            _rateInfo.style.fontSize = 10.5f;
            _rateInfo.style.color = MutedColor;
            _rateInfo.style.whiteSpace = WhiteSpace.Normal;
            _rateInfo.style.marginTop = 0f;
            _rateInfo.style.marginBottom = 4f;
            _root.Add(_rateInfo);

            _errorLabel = new Label();
            _errorLabel.name = "ActAudioInspectorError";
            _errorLabel.style.fontSize = 10f;
            _errorLabel.style.color = DangerColor;
            _errorLabel.style.whiteSpace = WhiteSpace.Normal;
            _errorLabel.style.marginTop = 2f;
            _errorLabel.style.marginBottom = 4f;
            _errorLabel.style.display = DisplayStyle.None;
            _root.Add(_errorLabel);

            var hint = new Label("音效不参与时长拉伸：pitch 固定为 1、不改播放速度，自然时长仅用于显示；length 只决定节点区间。" +
                                 "进入区间时在目标处播放（目标已有空闲 AudioSource 则借用并恢复原状态，否则挂专用播放器/子播放器），" +
                                 "退出、自然播完、Stop、重播或销毁时停止并清理，不残留声音或 AudioSource。只校验并标「需 Play 模式预览」，仅 Play 模式执行。");
            hint.name = "ActAudioHint";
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
            var clip = Find("clip");
            var path = clip == null ? null : clip.FindPropertyRelative("assetPath");
            return path == null ? string.Empty : (path.stringValue ?? string.Empty);
        }

        private float ReadFloat(string fieldName, float fallback)
        {
            var property = Find(fieldName);
            return property == null ? fallback : property.floatValue;
        }

        private bool ReadBool(string fieldName)
        {
            var property = Find(fieldName);
            return property != null && property.boolValue;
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
        /// 把 clip 路径写入 <c>clip.assetPath</c>（经 SerializedProperty → Undo）。null/空白写为空串。
        /// 只写 clip，不修改 length/volume/loop。返回是否产生了写回。
        /// </summary>
        public bool SetClipPath(string path)
        {
            var normalized = (path ?? string.Empty).Trim();
            var node = NodeProp();
            var clipProperty = node == null ? null : node.FindPropertyRelative("clip");
            var pathProperty = clipProperty == null ? null : clipProperty.FindPropertyRelative("assetPath");
            if (pathProperty == null)
            {
                ShowError("找不到序列化字段 clip.assetPath。");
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
            _clipLookupDirty = true;
            RefreshFromSerialized(true);
            NotifyPropertyChanged();
            return applied;
        }

        /// <summary>用选择的 AudioClip 资产设置 clip 路径（null 等同清空）。返回是否产生写回。</summary>
        public bool SelectClip(AudioClip clip)
        {
            if (clip == null)
            {
                return SetClipPath(string.Empty);
            }

            var assetPath = AssetDatabase.GetAssetPath(clip);
            if (string.IsNullOrEmpty(assetPath))
            {
                ShowError("所选 AudioClip 不是工程资产（没有资产路径），无法写入 AssetPath。");
                return false;
            }

            return SetClipPath(assetPath);
        }

        /// <summary>清空 clip 路径（可撤销）。只写 clip.assetPath，不动 length/volume/loop。</summary>
        public bool ClearClip()
        {
            return SetClipPath(string.Empty);
        }

        // ------------------------------------------------------------------ 事件

        private void OnPickerChanged(AudioClip clip)
        {
            if (_suppressEvents)
            {
                return;
            }

            SelectClip(clip);
        }

        private void OnPathFieldChanged(string value)
        {
            if (_suppressEvents)
            {
                return;
            }

            SetClipPath(value);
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
        /// </summary>
        public void RefreshFromSerialized(bool refreshClipLookup)
        {
            var path = ReadPath();
            if (refreshClipLookup || !string.Equals(path, _cachedClipPath, StringComparison.Ordinal))
            {
                _cachedClipPath = path;
                _clipLookupDirty = true;
            }

            if (_clipLookupDirty)
            {
                _clipLookupDirty = false;
                _cachedClip = string.IsNullOrWhiteSpace(path) ? null : AssetDatabase.LoadAssetAtPath<AudioClip>(path.Trim());
            }

            var clip = _cachedClip;
            NaturalDuration = clip == null ? 0f : clip.length;
            var volume = ReadFloat("volume", 1f);
            var loop = ReadBool("loop");
            EffectiveVolume = ActAudioNode.ClampVolume(volume);
            var volumeValid = !float.IsNaN(volume);
            var volumeInRange = volumeValid && volume >= 0f && volume <= 1f;

            _suppressEvents = true;
            try
            {
                if (_clipPicker != null && _clipPicker.value != clip)
                {
                    _clipPicker.SetValueWithoutNotify(clip);
                }

                if (_clipPathField != null && !string.Equals(_clipPathField.value, path, StringComparison.Ordinal))
                {
                    _clipPathField.SetValueWithoutNotify(path);
                }
            }
            finally
            {
                _suppressEvents = false;
            }

            if (_clipInfo != null)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    _clipInfo.text = "未指定音频片段：clip 路径为空（校验 Error，无法播放）。自然时长：未知；请选择 AudioClip 或手填 assetPath。";
                    _clipInfo.style.color = DangerColor;
                    _clipInfo.tooltip = string.Empty;
                }
                else if (clip == null)
                {
                    _clipInfo.text = "⚠ 当前工程找不到 AudioClip 资产：" + path.Trim() +
                                     "。播放准备时经 IAssetLoader 加载会失败并进入 Error。自然时长：未知。";
                    _clipInfo.style.color = WarningColor;
                    _clipInfo.tooltip = path.Trim();
                }
                else
                {
                    _clipInfo.text = "自然时长 = clip.length = " + F(clip.length) + " s（" + clip.name + "）· 仅用于显示";
                    _clipInfo.style.color = SuccessColor;
                    _clipInfo.tooltip = AssetDatabase.GetAssetPath(clip);
                }
            }

            if (_rateInfo != null)
            {
                if (!volumeValid)
                {
                    _rateInfo.text = "✗ volume 必须为数值（当前为 NaN）：校验 Error，无法播放。";
                    _rateInfo.style.color = DangerColor;
                }
                else if (string.IsNullOrWhiteSpace(path))
                {
                    _rateInfo.text = "音量钳制值 = " + F(EffectiveVolume) + " · loop = " + (loop ? "是" : "否") +
                                     " · pitch 固定 1（音效不参与时长拉伸）；选定片段后显示自然时长。";
                    _rateInfo.style.color = MutedColor;
                }
                else if (!volumeInRange)
                {
                    _rateInfo.text = "⚠ volume 超出 0..1（当前 " + F(volume) + "）：校验 Warning（不阻塞），播放时钳制为 " +
                                     F(EffectiveVolume) + " · loop = " + (loop ? "是" : "否") +
                                     " · pitch 固定 1（不变调/不拉伸）· 自然时长 D = " + F(NaturalDuration) + " s（仅显示）。";
                    _rateInfo.style.color = WarningColor;
                }
                else
                {
                    _rateInfo.text = "生效音量 = clamp(volume, 0, 1) = " + F(EffectiveVolume) + " · loop = " + (loop ? "是（循环播放）" : "否") +
                                     " · pitch 固定 1（不做时长拉伸/不变调）" +
                                     (clip != null ? " · 自然时长 D = " + F(NaturalDuration) + " s（仅显示，与 length 无关）" : string.Empty) + "。";
                    _rateInfo.style.color = SuccessColor;
                }

                _rateInfo.tooltip = "音效没有时长拉伸倍率：AudioSource.pitch 在播放期间固定为 1，节点 length 不改变播放速度或音调；自然时长 = clip.length 仅用于显示。";
            }

            ClearError();
        }

        private AudioClip ResolveClip()
        {
            var path = ReadPath();
            if (string.IsNullOrWhiteSpace(path))
            {
                _cachedClipPath = string.Empty;
                _cachedClip = null;
                _clipLookupDirty = false;
                return null;
            }

            if (!string.Equals(path, _cachedClipPath, StringComparison.Ordinal))
            {
                _cachedClipPath = path;
                _clipLookupDirty = true;
            }

            if (_clipLookupDirty)
            {
                _clipLookupDirty = false;
                _cachedClip = AssetDatabase.LoadAssetAtPath<AudioClip>(path.Trim());
            }

            return _cachedClip;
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
