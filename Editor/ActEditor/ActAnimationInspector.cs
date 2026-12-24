using System;
using System.Globalization;
using System.Text.RegularExpressions;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 「动画 / 动画片段」节点的自定义属性面板绘制器：clip 路径可手填（TextField）或通过 AnimationClip
    /// 资源选择器（ObjectField）选取；loop / speedMultiplier 走 PropertyField；全部写入经 SerializedProperty
    /// 并进入 Undo。只读显示 clip 自然时长 D、当前节点时长 L 与当前有效倍率（speedMultiplier × D / L）。
    /// 只有用户显式点击「将 length 设为自然时长」才会把 length 改成 clip.length（遵守 ≥0.01 与同轨道不重叠，
    /// 参与 Undo）；拉边、改速度、换片段都**不会**自动改写 length。
    /// 由 <see cref="ActNodeInspectorRegistry"/> 为运行时动画节点内置登记。
    /// </summary>
    public sealed class ActAnimationInspector : IActNodeCustomInspector
    {
        /// <summary>为选中节点创建属性面板内容。Creates the inspector body for an animation clip node.</summary>
        public VisualElement CreateInspector(ActNodeInspectorContext context)
        {
            return CreateEditor(context).Root;
        }

        /// <summary>创建一次属性面板编辑会话（每次重建属性面板调用一次）。Creates a per-rebuild editor session.</summary>
        public ActAnimationInspectorEditor CreateEditor(ActNodeInspectorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            return new ActAnimationInspectorEditor(context);
        }
    }

    /// <summary>动画片段节点属性面板的根元素：实现 <see cref="IActNodeInspectorRefresh"/> 供窗口在公共区时间编辑后刷新派生显示。</summary>
    public sealed class ActAnimationInspectorRoot : VisualElement, IActNodeInspectorRefresh
    {
        internal Action DerivedRefresh;

        /// <inheritdoc />
        public void RefreshDerived()
        {
            DerivedRefresh?.Invoke();
        }
    }

    /// <summary>
    /// 动画片段属性面板的一次编辑会话：clip 选择器/手填、loop、speedMultiplier、自然时长与有效倍率只读显示、
    /// 「将 length 设为自然时长」显式操作。所有写入走 SerializedProperty/PropertyField → Undo。
    /// </summary>
    public sealed class ActAnimationInspectorEditor
    {
        private const string InspectorName = "ActAnimationInspector";
        private const string NodePathPattern = @"tracks\.Array\.data\[(\d+)\]\.nodes\.Array\.data\[(\d+)\]";

        private static readonly Regex NodePathRegex = new Regex(NodePathPattern, RegexOptions.Compiled);
        private static readonly Color MutedColor = new Color(0.62f, 0.67f, 0.74f, 1f);
        private static readonly Color DangerColor = new Color(1f, 0.46f, 0.42f, 1f);
        private static readonly Color WarningColor = new Color(1f, 0.76f, 0.36f, 1f);
        private static readonly Color SuccessColor = new Color(0.55f, 0.85f, 0.62f, 1f);

        private readonly ActNodeInspectorContext _context;
        private readonly SerializedObject _serialized;
        private readonly string _nodePath;
        private readonly ActAnimationInspectorRoot _root;

        private ObjectField _clipPicker;
        private TextField _clipPathField;
        private Button _clearClipButton;
        private Label _clipInfo;
        private PropertyField _loopField;
        private PropertyField _speedField;
        private Label _rateInfo;
        private Label _errorLabel;
        private Button _applyNaturalLengthButton;

        private bool _suppressEvents;
        private string _cachedClipPath;
        private AnimationClip _cachedClip;
        private bool _clipLookupDirty = true;

        internal ActAnimationInspectorEditor(ActNodeInspectorContext context)
        {
            _context = context;
            _serialized = context.SerializedObject;
            _nodePath = context.NodeProperty.propertyPath;
            _root = new ActAnimationInspectorRoot { name = InspectorName };
            _root.style.flexDirection = FlexDirection.Column;
            _root.style.flexShrink = 0f;
            _root.DerivedRefresh = RefreshDerived;

            Build();
            RefreshFromSerialized(true);
        }

        /// <summary>本次编辑会话的根元素（注入属性面板的“节点字段”区）。Root element injected into the inspector.</summary>
        public VisualElement Root => _root;

        /// <summary>当前解析到的动画片段（按路径经 AssetDatabase 查找；未找到为 null）。Currently resolved clip, or null.</summary>
        public AnimationClip Clip => ResolveClip();

        /// <summary>当前有效倍率 = speedMultiplier × D / L（D=clip.length；无效时 0）。Last computed effective rate.</summary>
        public float EffectiveRate { get; private set; }

        // ------------------------------------------------------------------ 构建

        private void Build()
        {
            AddSectionTitle(_root, "动画片段（AnimationClip）");

            _clipPicker = new ObjectField("AnimationClip 资源选择")
            {
                name = "ActAnimationClipPicker",
                objectType = typeof(AnimationClip),
                allowSceneObjects = false,
                tooltip = "选择工程里的 AnimationClip 资产：把其资产路径写入 clip.assetPath（经 SerializedProperty，Undo 生效）。"
            };
            _clipPicker.style.marginLeft = 0f;
            _clipPicker.style.marginRight = 0f;
            _clipPicker.style.marginTop = 0f;
            _clipPicker.style.marginBottom = 2f;
            _clipPicker.RegisterValueChangedCallback(evt => OnPickerChanged(evt.newValue as AnimationClip));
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
                name = "ActAnimationClipPathField",
                isDelayed = true,
                tooltip = "AssetPath<AnimationClip>.assetPath：手动输入工程内 AnimationClip 资产路径（如 Assets/Res/Act/Clips/Walk.anim）；回车或失焦提交，Undo 生效。也可用上方选择器。"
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

            _clearClipButton = new Button(() => ClearClip()) { text = "清除", name = "ActAnimationClearClipButton", tooltip = "清空 clip 路径（可撤销）" };
            StyleSmallButton(_clearClipButton);
            _clearClipButton.style.marginLeft = 4f;
            pathRow.Add(_clearClipButton);
            _root.Add(pathRow);

            _clipInfo = new Label();
            _clipInfo.name = "ActAnimationClipInfo";
            _clipInfo.style.fontSize = 10.5f;
            _clipInfo.style.color = MutedColor;
            _clipInfo.style.whiteSpace = WhiteSpace.Normal;
            _clipInfo.style.marginTop = 2f;
            _clipInfo.style.marginBottom = 6f;
            _root.Add(_clipInfo);

            AddSectionTitle(_root, "播放设置（SerializedProperty / Undo）");
            _loopField = AddBoundField(_root, "loop", "循环（loop：源时间对 clip.length 取模）", "ActAnimationLoopField");
            _speedField = AddBoundField(_root, "speedMultiplier", "速度倍率（speedMultiplier，默认 1）", "ActAnimationSpeedField");

            AddSectionTitle(_root, "自然时长与有效倍率");
            _rateInfo = new Label();
            _rateInfo.name = "ActAnimationRateInfo";
            _rateInfo.style.fontSize = 10.5f;
            _rateInfo.style.color = MutedColor;
            _rateInfo.style.whiteSpace = WhiteSpace.Normal;
            _rateInfo.style.marginTop = 0f;
            _rateInfo.style.marginBottom = 4f;
            _root.Add(_rateInfo);

            _applyNaturalLengthButton = new Button(() => ApplyNaturalLength())
            {
                name = "ActAnimationApplyNaturalLengthButton",
                text = "将 length 设为自然时长",
                tooltip = "显式操作：把本节点的 length 设为 clip.length（自然时长 D）。经 SerializedProperty 写入并记录 Undo，遵守 length ≥ 0.01 与同轨道不重叠；" +
                          "不会在拉边、改 speedMultiplier、切换片段时自动触发。"
            };
            StyleSmallButton(_applyNaturalLengthButton);
            _applyNaturalLengthButton.style.alignSelf = Align.FlexStart;
            _applyNaturalLengthButton.style.marginTop = 2f;
            _applyNaturalLengthButton.style.marginBottom = 2f;
            _root.Add(_applyNaturalLengthButton);

            _errorLabel = new Label();
            _errorLabel.name = "ActAnimationInspectorError";
            _errorLabel.style.fontSize = 10f;
            _errorLabel.style.color = DangerColor;
            _errorLabel.style.whiteSpace = WhiteSpace.Normal;
            _errorLabel.style.marginTop = 2f;
            _errorLabel.style.marginBottom = 4f;
            _errorLabel.style.display = DisplayStyle.None;
            _root.Add(_errorLabel);

            var hint = new Label("时长拉伸：源时间 = 局部时间 × speedMultiplier × clip.length / length（拉长变慢、压短变快）；" +
                                 "循环时对 clip.length 取模（节点末回到 0），非循环到 clip 末停末帧。Runner.Speed 只改时间轴推进速度，不改本映射。" +
                                 "修改 length（时间轴拉边或公共区时长输入）后，下一次求值/预览立即使用新倍率，不会缓存旧倍率。");
            hint.name = "ActAnimationHint";
            hint.style.fontSize = 9.5f;
            hint.style.color = MutedColor;
            hint.style.whiteSpace = WhiteSpace.Normal;
            hint.style.marginTop = 4f;
            hint.style.marginBottom = 2f;
            _root.Add(hint);
            // 注：PropertyField（loop / speedMultiplier）的改动冒泡到属性面板滚动区，窗口在
            // OnInspectorSerializedPropertyChanged 末尾经 IActNodeInspectorRefresh.RefreshDerived() 刷新本面板的只读显示。
            // 这里不自行订阅 SerializedPropertyChangeEvent，避免在绑定完成前重读序列化对象。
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
        /// 只写 clip，不修改 length（换片段不会自动改写节点时长）。返回是否产生了写回。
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

        /// <summary>用选择的 AnimationClip 资产设置 clip 路径（null 等同清空）。返回是否产生写回。</summary>
        public bool SelectClip(AnimationClip clip)
        {
            if (clip == null)
            {
                return SetClipPath(string.Empty);
            }

            var assetPath = AssetDatabase.GetAssetPath(clip);
            if (string.IsNullOrEmpty(assetPath))
            {
                ShowError("所选 AnimationClip 不是工程资产（没有资产路径），无法写入 AssetPath。");
                return false;
            }

            return SetClipPath(assetPath);
        }

        /// <summary>清空 clip 路径（可撤销）。只写 clip.assetPath，不动 length/loop/speedMultiplier。</summary>
        public bool ClearClip()
        {
            return SetClipPath(string.Empty);
        }

        /// <summary>
        /// 显式用户操作：把本节点 <c>length</c> 设为当前 clip 的自然时长 D=<c>clip.length</c>。
        /// 走 <see cref="ActNodeProperties.EditTime"/>（≥0.01、同轨道不重叠校验 + 经 SerializedProperty 的 Undo）；
        /// 失败时在面板显示红色原因且不写资产；返回 null 表示成功，否则为失败原因。D 非正时不写。
        /// </summary>
        public string ApplyNaturalLength()
        {
            var clip = ResolveClip();
            if (clip == null)
            {
                const string missing = "未找到可用的动画片段资产：先选择/填写存在的 AnimationClip path，再应用自然时长。";
                ShowError(missing);
                return missing;
            }

            var natural = clip.length;
            if (!(natural > 0f) || float.IsInfinity(natural))
            {
                var invalid = "片段自然时长无效（clip.length = " + F(natural) + " s）：不会把 length 设为该值。";
                ShowError(invalid);
                return invalid;
            }

            if (!TryGetIndices(out var trackIndex, out var nodeIndex))
            {
                const string noIndices = "无法从序列化路径定位节点，未修改 length。";
                ShowError(noIndices);
                return noIndices;
            }

            var error = ActNodeProperties.EditTime(_serialized, trackIndex, nodeIndex, ReadFloat("start", 0f), natural);
            if (error != null)
            {
                ShowError("未修改 length：" + error);
                return error;
            }

            ClearError();
            MarkDirty();
            RefreshFromSerialized(false);
            NotifyPropertyChanged();
            return null;
        }

        private bool TryGetIndices(out int trackIndex, out int nodeIndex)
        {
            trackIndex = -1;
            nodeIndex = -1;
            var match = NodePathRegex.Match(_nodePath ?? string.Empty);
            if (!match.Success)
            {
                return false;
            }

            return int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out trackIndex) &&
                   int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out nodeIndex);
        }

        // ------------------------------------------------------------------ 事件

        private void OnPickerChanged(AnimationClip clip)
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
        /// 从当前序列化值刷新全部只读显示与控件（不写资产、不发序列化事件）。供构造、字段改动与窗口的
        /// 公共区时间编辑后调用（<see cref="IActNodeInspectorRefresh"/>）。<paramref name="refreshClipLookup"/>
        /// 为 true 时重新经 AssetDatabase 解析 clip 路径（路径变化/重建时）；false 时复用缓存（只改了倍率/时长）。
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
                _cachedClip = string.IsNullOrWhiteSpace(path) ? null : AssetDatabase.LoadAssetAtPath<AnimationClip>(path.Trim());
            }

            var clip = _cachedClip;
            var natural = clip == null ? 0f : clip.length;
            var length = ReadFloat("length", 0f);
            var speed = ReadFloat("speedMultiplier", 1f);
            var loop = ReadBool("loop");
            var speedValid = speed > 0f && !float.IsInfinity(speed);
            EffectiveRate = ActNodeCompileContext.ComputePlaybackRate(natural, length, speed);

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
                    _clipInfo.text = "未指定动画片段：clip 路径为空（校验 Error，无法播放）。自然时长：未知；请选择 AnimationClip 或手填 assetPath。";
                    _clipInfo.style.color = DangerColor;
                    _clipInfo.tooltip = string.Empty;
                }
                else if (clip == null)
                {
                    _clipInfo.text = "⚠ 当前工程找不到 AnimationClip 资产：" + path.Trim() +
                                     "。播放准备时经 IAssetLoader 加载会失败并进入 Error。自然时长：未知。";
                    _clipInfo.style.color = WarningColor;
                    _clipInfo.tooltip = path.Trim();
                }
                else
                {
                    _clipInfo.text = "自然时长 D = clip.length = " + F(clip.length) + " s（" + clip.name + "）";
                    _clipInfo.style.color = SuccessColor;
                    _clipInfo.tooltip = AssetDatabase.GetAssetPath(clip);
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
                    _rateInfo.text = "节点时长 L = " + F(length) + " s；选定片段后显示自然时长与有效倍率。";
                    _rateInfo.style.color = MutedColor;
                }
                else if (clip == null)
                {
                    _rateInfo.text = "节点时长 L = " + F(length) + " s；speedMultiplier = " + F(speed) + "；片段资产未知，无法计算有效倍率。";
                    _rateInfo.style.color = MutedColor;
                }
                else if (!(natural > 0f))
                {
                    _rateInfo.text = "节点时长 L = " + F(length) + " s；自然时长 D = 0 s → 源时间恒为 0（有效倍率 0，非阻塞 Warning）。";
                    _rateInfo.style.color = WarningColor;
                }
                else
                {
                    _rateInfo.text = "节点时长 L = " + F(length) + " s · speedMultiplier = " + F(speed) + " · 自然时长 D = " +
                                     F(natural) + " s → 有效倍率 = " + F(EffectiveRate) + "（源时间 = 局部时间 × " + F(EffectiveRate) + "）" +
                                     (loop ? " · 循环（对 D 取模）" : " · 非循环（到 D 停末帧）");
                    _rateInfo.style.color = SuccessColor;
                }

                _rateInfo.tooltip = "有效倍率 = speedMultiplier × clip.length / length；每次读当前 length，不缓存旧倍率。";
            }

            if (_applyNaturalLengthButton != null)
            {
                var canApply = clip != null && natural > 0f && !float.IsInfinity(natural);
                _applyNaturalLengthButton.SetEnabled(canApply);
                _applyNaturalLengthButton.tooltip = canApply
                    ? "显式操作：把本节点 length 设为 clip.length = " + F(natural) + " s（经 SerializedProperty + Undo；遵守 ≥0.01 与同轨道不重叠）。"
                    : "需要先选定一个存在且自然时长 > 0 的 AnimationClip 资产。";
            }
        }

        private AnimationClip ResolveClip()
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
                _cachedClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path.Trim());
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
