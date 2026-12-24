using System;
using System.Collections.Generic;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 「属性 / 数值属性」节点的自定义属性面板绘制器：全部字段经 SerializedProperty / PropertyField 编辑（Undo 生效），
    /// 目标组件类型与数值字段提供可搜索下拉列表（改组件类型后重列字段），并保留手填文本回退。
    /// 由 <see cref="ActNodeInspectorRegistry"/> 为运行时节点类型内置登记（UFlow.Editor 无需让运行时引用编辑器特性）。
    /// </summary>
    public sealed class ActNumericPropertyInspector : IActNodeCustomInspector
    {
        /// <summary>为选中节点创建属性面板内容。Creates the inspector body for a numeric property node.</summary>
        public VisualElement CreateInspector(ActNodeInspectorContext context)
        {
            return CreateEditor(context).Root;
        }

        /// <summary>创建一次属性面板编辑会话（每次重建属性面板调用一次；状态覆盖该次会话的筛选/展开）。</summary>
        public ActNumericPropertyEditor CreateEditor(ActNodeInspectorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            return new ActNumericPropertyEditor(context);
        }
    }

    /// <summary>
    /// 数值属性属性面板的一次编辑会话：可搜索的组件类型/数值字段选择器、手填回退、全部字段 PropertyField
    /// （起值、终值、Unity AnimationCurve 曲线编辑器、混合方式、结束行为）。拾取与手填都通过 SerializedProperty
    /// 写回，因此进入 Undo 并触发窗口校验/时间轴刷新。
    /// </summary>
    public sealed class ActNumericPropertyEditor
    {
        private static readonly Color MutedColor = new Color(0.62f, 0.67f, 0.74f, 1f);
        private static readonly Color DangerColor = new Color(1f, 0.46f, 0.42f, 1f);
        private static readonly Color SuccessColor = new Color(0.55f, 0.85f, 0.62f, 1f);
        private static readonly Color AccentColor = new Color(0.36f, 0.68f, 1f, 1f);
        private static readonly Color RowColor = new Color(0.18f, 0.2f, 0.24f, 1f);
        private static readonly Color RowSelectedColor = new Color(0.16f, 0.33f, 0.52f, 1f);
        private static readonly Color ListColor = new Color(0.1f, 0.11f, 0.135f, 0.9f);

        private readonly ActNodeInspectorContext _context;
        private readonly SerializedObject _serialized;
        private readonly string _nodePath;
        private readonly VisualElement _root;

        private TextField _componentSearch;
        private Button _componentToggle;
        private Label _componentSummary;
        private ScrollView _componentList;
        private PropertyField _componentRaw;
        private TextField _fieldSearch;
        private Button _fieldToggle;
        private Label _fieldSummary;
        private ScrollView _fieldList;
        private PropertyField _fieldRaw;
        private PropertyField _declaringRaw;
        private Label _bindingInfo;

        private string _componentFilter = string.Empty;
        private string _fieldFilter = string.Empty;
        private bool _componentExpanded = true;
        private bool _fieldExpanded = true;
        private string _componentOptionsKey;
        private Type _fieldOptionsType;
        private string _fieldOptionsKey;
        private bool _componentOptionsDirty = true;
        private bool _fieldOptionsDirty = true;
        private bool _suppressRawEvents;

        private readonly List<Type> _componentMatches = new List<Type>();
        private readonly List<ActNumericFieldDescriptor> _fieldMatches = new List<ActNumericFieldDescriptor>();

        internal ActNumericPropertyEditor(ActNodeInspectorContext context)
        {
            _context = context;
            _serialized = context.SerializedObject;
            _nodePath = context.NodeProperty.propertyPath;
            _root = new VisualElement { name = "ActNumericInspector" };
            _root.style.flexDirection = FlexDirection.Column;
            _root.style.flexShrink = 0f;

            Build();
            RefreshFromSerialized();
        }

        /// <summary>本次编辑会话的根元素（注入到属性面板的“节点字段”区）。</summary>
        public VisualElement Root => _root;

        /// <summary>组件类型下拉当前列出的类型（受搜索文本过滤）。Currently listed component types.</summary>
        public IReadOnlyList<Type> VisibleComponentTypes => _componentMatches;

        /// <summary>数值字段下拉当前列出的字段（受当前组件类型与搜索文本过滤）。Currently listed numeric fields.</summary>
        public IReadOnlyList<ActNumericFieldDescriptor> VisibleFields => _fieldMatches;

        // ------------------------------------------------------------------ 构建

        private void Build()
        {
            AddSectionTitle(_root, "目标绑定（组件类型 / 数值字段）");

            // 组件类型：搜索 + 可折叠列表 + 手填回退。
            _componentSearch = new TextField
            {
                name = "ActNumericComponentSearch",
                tooltip = "输入关键字过滤已加载的 Component 子类（忽略大小写）；点选一项即写入组件类型并重列数值字段。"
            };
            _componentSearch.style.marginTop = 0f;
            _componentSearch.style.marginBottom = 2f;
            _componentSearch.RegisterValueChangedCallback(evt =>
            {
                _componentFilter = evt.newValue ?? string.Empty;
                RebuildComponentOptions();
            });
            _root.Add(_componentSearch);

            var componentRow = new VisualElement();
            componentRow.style.flexDirection = FlexDirection.Row;
            componentRow.style.alignItems = Align.Center;
            componentRow.style.marginBottom = 2f;
            _componentToggle = new Button(() => SetComponentPickerExpanded(!_componentExpanded))
            {
                name = "ActNumericComponentToggle",
                tooltip = "展开/收起已加载 Component 子类列表"
            };
            StyleSmallButton(_componentToggle);
            componentRow.Add(_componentToggle);
            _componentSummary = new Label();
            _componentSummary.name = "ActNumericComponentSummary";
            _componentSummary.style.fontSize = 10f;
            _componentSummary.style.color = MutedColor;
            _componentSummary.style.whiteSpace = WhiteSpace.Normal;
            _componentSummary.style.flexShrink = 1f;
            _componentSummary.style.marginLeft = 4f;
            componentRow.Add(_componentSummary);
            _root.Add(componentRow);

            _componentList = new ScrollView(ScrollViewMode.Vertical) { name = "ActNumericComponentList" };
            StyleList(_componentList);
            _root.Add(_componentList);

            _componentRaw = AddBoundField(_root, "componentTypeName", "组件类型（手填回退：程序集限定名 / 完整类型名）",
                "ActNumericComponentRawField");
            if (_componentRaw != null)
            {
                _componentRaw.RegisterCallback<SerializedPropertyChangeEvent>(OnRawSerializedFieldChanged);
            }

            // 数值字段：搜索 + 可折叠列表 + 手填回退。
            var fieldCaption = new Label("数值字段（float / int / double 实例字段：public 或 [SerializeField]，含继承）");
            fieldCaption.style.fontSize = 10f;
            fieldCaption.style.color = MutedColor;
            fieldCaption.style.whiteSpace = WhiteSpace.Normal;
            fieldCaption.style.marginTop = 4f;
            fieldCaption.style.marginBottom = 2f;
            _root.Add(fieldCaption);

            _fieldSearch = new TextField
            {
                name = "ActNumericFieldSearch",
                tooltip = "输入关键字过滤当前组件类型的可用数值字段；点选一项即写入字段名与声明类型。"
            };
            _fieldSearch.style.marginTop = 0f;
            _fieldSearch.style.marginBottom = 2f;
            _fieldSearch.RegisterValueChangedCallback(evt =>
            {
                _fieldFilter = evt.newValue ?? string.Empty;
                RebuildFieldOptions();
            });
            _root.Add(_fieldSearch);

            var fieldRow = new VisualElement();
            fieldRow.style.flexDirection = FlexDirection.Row;
            fieldRow.style.alignItems = Align.Center;
            fieldRow.style.marginBottom = 2f;
            _fieldToggle = new Button(() => SetFieldPickerExpanded(!_fieldExpanded))
            {
                name = "ActNumericFieldToggle",
                tooltip = "展开/收起当前组件类型的数值字段列表"
            };
            StyleSmallButton(_fieldToggle);
            fieldRow.Add(_fieldToggle);
            _fieldSummary = new Label();
            _fieldSummary.name = "ActNumericFieldSummary";
            _fieldSummary.style.fontSize = 10f;
            _fieldSummary.style.color = MutedColor;
            _fieldSummary.style.whiteSpace = WhiteSpace.Normal;
            _fieldSummary.style.flexShrink = 1f;
            _fieldSummary.style.marginLeft = 4f;
            fieldRow.Add(_fieldSummary);
            _root.Add(fieldRow);

            _fieldList = new ScrollView(ScrollViewMode.Vertical) { name = "ActNumericFieldList" };
            StyleList(_fieldList);
            _root.Add(_fieldList);

            _fieldRaw = AddBoundField(_root, "fieldName", "字段名（手填回退）", "ActNumericFieldRawField");
            if (_fieldRaw != null)
            {
                _fieldRaw.RegisterCallback<SerializedPropertyChangeEvent>(OnRawSerializedFieldChanged);
            }

            _declaringRaw = AddBoundField(_root, "fieldDeclaringTypeName", "声明类型（选择器自动填写；手填字段名时清空以按名称解析）",
                "ActNumericDeclaringTypeRawField");
            if (_declaringRaw != null)
            {
                _declaringRaw.RegisterCallback<SerializedPropertyChangeEvent>(OnRawSerializedFieldChanged);
            }

            _bindingInfo = new Label();
            _bindingInfo.name = "ActNumericBindingInfo";
            _bindingInfo.style.fontSize = 10f;
            _bindingInfo.style.whiteSpace = WhiteSpace.Normal;
            _bindingInfo.style.marginTop = 2f;
            _bindingInfo.style.marginBottom = 4f;
            _root.Add(_bindingInfo);

            // 数值与曲线：全部走 PropertyField（Undo 生效，AnimationCurve 使用 Unity 自带曲线编辑器）。
            AddSectionTitle(_root, "数值与曲线");
            AddBoundField(_root, "fromValue", "起值 (from)", "ActNumericFromField");
            AddBoundField(_root, "toValue", "终值 (to)", "ActNumericToField");

            var curveField = AddBoundField(_root, "curve", "归一化曲线（x 限 0..1，y 可过冲）", "ActNumericCurveField");
            if (curveField != null)
            {
                curveField.tooltip = "Unity 自带 AnimationCurve 字段：点击曲线缩略图打开曲线编辑器；默认线性两点 (0,0)→(1,1)。";
            }

            AddBoundField(_root, "blendMode", "混合方式", "ActNumericBlendField");
            AddBoundField(_root, "endBehavior", "结束行为", "ActNumericEndField");

            var hint = new Label("u = clamp01((t - start) / length)；值 = from + (to - from) * curve(u)。" +
                                 "int 以 double 计算，最终写入四舍五入（中点远离零）。同一字段多节点按 轨道升序 → start 升序 → id 字典序 合成。");
            hint.name = "ActNumericHint";
            hint.style.fontSize = 9.5f;
            hint.style.color = MutedColor;
            hint.style.whiteSpace = WhiteSpace.Normal;
            hint.style.marginTop = 3f;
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

        private static void StyleList(ScrollView list)
        {
            list.style.maxHeight = 124f;
            list.style.minHeight = 0f;
            list.style.marginBottom = 4f;
            list.style.backgroundColor = ListColor;
            list.style.borderTopLeftRadius = 3f;
            list.style.borderTopRightRadius = 3f;
            list.style.borderBottomLeftRadius = 3f;
            list.style.borderBottomRightRadius = 3f;
            list.style.paddingLeft = 3f;
            list.style.paddingRight = 3f;
            list.style.paddingTop = 3f;
            list.style.paddingBottom = 3f;
            list.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            list.verticalScrollerVisibility = ScrollerVisibility.Auto;
            list.contentContainer.style.flexDirection = FlexDirection.Column;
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

        private static void StyleOptionButton(Button button, bool selected)
        {
            button.style.fontSize = 10f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 0f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 2f;
            button.style.paddingLeft = 6f;
            button.style.paddingRight = 6f;
            button.style.paddingTop = 2f;
            button.style.paddingBottom = 2f;
            button.style.unityTextAlign = TextAnchor.MiddleLeft;
            button.style.backgroundColor = selected ? RowSelectedColor : RowColor;
            button.style.color = new Color(0.9f, 0.93f, 0.98f, 1f);
            button.style.borderTopLeftRadius = 3f;
            button.style.borderTopRightRadius = 3f;
            button.style.borderBottomLeftRadius = 3f;
            button.style.borderBottomRightRadius = 3f;
            button.style.overflow = Overflow.Hidden;
            button.style.textOverflow = TextOverflow.Ellipsis;
            button.style.whiteSpace = WhiteSpace.NoWrap;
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

        private string ReadString(string fieldName)
        {
            var property = Find(fieldName);
            return property == null ? string.Empty : (property.stringValue ?? string.Empty);
        }

        /// <summary>
        /// 手填回退字段的变更处理（属性面板的 PropertyField 变更事件冒泡触发；测试可直接调用）：
        /// 手填字段名时清掉可能过期的声明类型，再按当前序列化值重新解析/重列候选。
        /// </summary>
        public void OnRawSerializedFieldChanged(SerializedPropertyChangeEvent evt)
        {
            if (_suppressRawEvents)
            {
                return;
            }

            _componentOptionsDirty = true;
            _fieldOptionsDirty = true;

            // Manual fallback: a hand-typed field name (or hand-changed declaring type) may leave a stale declaring type
            // that no longer resolves the field while the hierarchy walk would. Drop it so the hand-typed name resolves.
            var fieldName = ReadString("fieldName");
            var declaringName = ReadString("fieldDeclaringTypeName");
            if (fieldName.Length > 0 && declaringName.Length > 0 &&
                ActNumericFieldResolver.TryResolveComponentType(ReadString("componentTypeName"), out var componentType, out _) &&
                !ActNumericFieldResolver.TryResolveField(componentType, fieldName, declaringName, out _, out _, out _) &&
                ActNumericFieldResolver.TryResolveField(componentType, fieldName, string.Empty, out _, out _, out _))
            {
                var declaring = Find("fieldDeclaringTypeName");
                if (declaring != null && !string.IsNullOrEmpty(declaring.stringValue))
                {
                    declaring.stringValue = string.Empty;
                    _serialized.ApplyModifiedProperties();
                    EditorUtility.SetDirty(_serialized.targetObject);
                }
            }

            RefreshFromSerialized();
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

        // ------------------------------------------------------------------ 选择器公开操作（按钮/选择器/测试共用）

        /// <summary>
        /// 选择组件类型（写入程序集限定名）：若当前字段在新类型上仍可解析则保留，否则清空字段与声明类型并重列字段。
        /// 返回是否产生了写回（写入经 SerializedProperty，进入 Undo，并通知窗口刷新校验/时间轴）。
        /// </summary>
        public bool SelectComponentType(Type componentType)
        {
            if (componentType == null || componentType.IsAbstract || componentType.IsInterface ||
                componentType.ContainsGenericParameters || !typeof(Component).IsAssignableFrom(componentType))
            {
                return false;
            }

            var node = NodeProp();
            var typeProp = node == null ? null : node.FindPropertyRelative("componentTypeName");
            var fieldProp = node == null ? null : node.FindPropertyRelative("fieldName");
            var declaringProp = node == null ? null : node.FindPropertyRelative("fieldDeclaringTypeName");
            if (typeProp == null || fieldProp == null || declaringProp == null)
            {
                return false;
            }

            var newTypeName = componentType.AssemblyQualifiedName ?? componentType.FullName;
            var currentField = fieldProp.stringValue ?? string.Empty;
            var currentDeclaring = declaringProp.stringValue ?? string.Empty;
            var keepField = false;
            var nextDeclaring = currentDeclaring;
            if (currentField.Length > 0)
            {
                if (ActNumericFieldResolver.TryResolveField(componentType, currentField, currentDeclaring, out _, out _, out _))
                {
                    keepField = true;
                }
                else if (ActNumericFieldResolver.TryResolveField(componentType, currentField, string.Empty, out _, out _, out _))
                {
                    keepField = true;
                    nextDeclaring = string.Empty;
                }
            }

            var nextField = keepField ? currentField : string.Empty;
            if (!keepField)
            {
                nextDeclaring = string.Empty;
            }

            var changed = false;
            if (!string.Equals(typeProp.stringValue, newTypeName, StringComparison.Ordinal))
            {
                typeProp.stringValue = newTypeName;
                changed = true;
            }

            if (!string.Equals(fieldProp.stringValue, nextField, StringComparison.Ordinal))
            {
                fieldProp.stringValue = nextField;
                changed = true;
            }

            if (!string.Equals(declaringProp.stringValue, nextDeclaring, StringComparison.Ordinal))
            {
                declaringProp.stringValue = nextDeclaring;
                changed = true;
            }

            if (!changed)
            {
                RefreshFromSerialized();
                return false;
            }

            var applied = _serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(_serialized.targetObject);
            _componentOptionsDirty = true;
            _fieldOptionsDirty = true;
            RefreshFromSerialized();
            NotifyPropertyChanged();
            return applied;
        }

        /// <summary>
        /// 选择当前组件类型下的数值字段：写入字段名与规范声明类型（经 SerializedProperty → Undo）。
        /// 字段不合法/未选组件类型时返回 false 且不写回。
        /// </summary>
        public bool SelectField(string fieldName, string declaringTypeName = null)
        {
            var node = NodeProp();
            var typeProp = node == null ? null : node.FindPropertyRelative("componentTypeName");
            var fieldProp = node == null ? null : node.FindPropertyRelative("fieldName");
            var declaringProp = node == null ? null : node.FindPropertyRelative("fieldDeclaringTypeName");
            if (typeProp == null || fieldProp == null || declaringProp == null)
            {
                return false;
            }

            if (!ActNumericFieldResolver.TryResolveComponentType(typeProp.stringValue, out var componentType, out _))
            {
                return false;
            }

            var declaring = declaringTypeName ?? string.Empty;
            if (!ActNumericFieldResolver.TryResolveField(componentType, fieldName, declaring, out var field, out _, out _))
            {
                return false;
            }

            var nextField = fieldName == null ? string.Empty : fieldName.Trim();
            var nextDeclaring = field.DeclaringType.FullName ?? string.Empty;
            var changed = false;
            if (!string.Equals(fieldProp.stringValue, nextField, StringComparison.Ordinal))
            {
                fieldProp.stringValue = nextField;
                changed = true;
            }

            if (!string.Equals(declaringProp.stringValue, nextDeclaring, StringComparison.Ordinal))
            {
                declaringProp.stringValue = nextDeclaring;
                changed = true;
            }

            if (!changed)
            {
                RefreshFromSerialized();
                return false;
            }

            var applied = _serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(_serialized.targetObject);
            _fieldOptionsDirty = true;
            RefreshFromSerialized();
            NotifyPropertyChanged();
            return applied;
        }

        /// <summary>设置组件类型搜索文本并重列候选（空文本列出全部）。</summary>
        public void SetComponentSearch(string text)
        {
            _componentFilter = text ?? string.Empty;
            if (_componentSearch != null && !string.Equals(_componentSearch.value, _componentFilter, StringComparison.Ordinal))
            {
                _componentSearch.SetValueWithoutNotify(_componentFilter);
            }

            RebuildComponentOptions();
        }

        /// <summary>设置数值字段搜索文本并重列候选（空文本列出当前组件类型的全部数值字段）。</summary>
        public void SetFieldSearch(string text)
        {
            _fieldFilter = text ?? string.Empty;
            if (_fieldSearch != null && !string.Equals(_fieldSearch.value, _fieldFilter, StringComparison.Ordinal))
            {
                _fieldSearch.SetValueWithoutNotify(_fieldFilter);
            }

            RebuildFieldOptions();
        }

        /// <summary>展开/收起组件类型候选列表。</summary>
        public void SetComponentPickerExpanded(bool expanded)
        {
            _componentExpanded = expanded;
            ApplyExpansion();
        }

        /// <summary>展开/收起数值字段候选列表。</summary>
        public void SetFieldPickerExpanded(bool expanded)
        {
            _fieldExpanded = expanded;
            ApplyExpansion();
        }

        // ------------------------------------------------------------------ 刷新

        private void RefreshFromSerialized()
        {
            var typeName = ReadString("componentTypeName");
            var fieldName = ReadString("fieldName");
            var declaringTypeName = ReadString("fieldDeclaringTypeName");

            var typeOk = ActNumericFieldResolver.TryResolveComponentType(typeName, out var componentType, out var typeError);
            var fieldOk = false;
            System.Reflection.FieldInfo field = null;
            var fieldError = null as string;
            if (typeOk)
            {
                fieldOk = ActNumericFieldResolver.TryResolveField(componentType, fieldName, declaringTypeName, out field,
                    out _, out fieldError);
            }

            if (_componentSummary != null)
            {
                _componentSummary.text = typeOk
                    ? "当前：" + componentType.Name + "（" + (componentType.Namespace ?? "global") + "）"
                    : (string.IsNullOrWhiteSpace(typeName) ? "当前：未选择组件类型" : "当前：" + typeName.Trim() + "（无法解析）");
                _componentSummary.style.color = typeOk ? MutedColor : (string.IsNullOrWhiteSpace(typeName) ? MutedColor : DangerColor);
                _componentSummary.tooltip = typeOk ? componentType.FullName : typeName;
            }

            if (_fieldSummary != null)
            {
                _fieldSummary.text = fieldOk
                    ? "当前：" + field.Name + "（" + field.FieldType.Name + " · " + field.DeclaringType.Name + "）"
                    : (string.IsNullOrWhiteSpace(fieldName) ? "当前：未选择字段" : "当前：" + fieldName.Trim() + "（无效）");
                _fieldSummary.style.color = fieldOk ? MutedColor : (string.IsNullOrWhiteSpace(fieldName) ? MutedColor : DangerColor);
                _fieldSummary.tooltip = fieldOk ? field.DeclaringType.FullName + "." + field.Name + " · " + field.FieldType.Name : fieldName;
            }

            if (_bindingInfo != null)
            {
                if (!typeOk)
                {
                    _bindingInfo.text = "✗ " + (typeError ?? "组件类型无效");
                    _bindingInfo.style.color = DangerColor;
                }
                else if (!fieldOk)
                {
                    _bindingInfo.text = "✗ " + (fieldError ?? "数值字段无效");
                    _bindingInfo.style.color = DangerColor;
                }
                else
                {
                    _bindingInfo.text = "✓ 已解析目标字段：" + componentType.Name + "." + field.Name + "（" + field.FieldType.Name +
                                        "，声明类型 " + field.DeclaringType.Name + "）";
                    _bindingInfo.style.color = SuccessColor;
                }
            }

            if (_componentOptionsDirty || !string.Equals(_componentOptionsKey, _componentFilter, StringComparison.Ordinal))
            {
                RebuildComponentOptions(componentType);
            }

            if (_fieldOptionsDirty || _fieldOptionsType != componentType ||
                !string.Equals(_fieldOptionsKey, _fieldFilter, StringComparison.Ordinal))
            {
                RebuildFieldOptions();
            }

            ApplyExpansion();
        }

        private void ApplyExpansion()
        {
            if (_componentList != null)
            {
                _componentList.style.display = _componentExpanded ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (_componentToggle != null)
            {
                _componentToggle.text = _componentExpanded ? "▾ 收起组件列表" : "▸ 展开组件列表";
            }

            if (_fieldList != null)
            {
                _fieldList.style.display = _fieldExpanded ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (_fieldToggle != null)
            {
                _fieldToggle.text = _fieldExpanded ? "▾ 收起字段列表" : "▸ 展开字段列表";
            }
        }

        private void RebuildComponentOptions()
        {
            Type selected = null;
            if (ActNumericFieldResolver.TryResolveComponentType(ReadString("componentTypeName"), out var resolved, out _))
            {
                selected = resolved;
            }

            RebuildComponentOptions(selected);
        }

        private void RebuildComponentOptions(Type selected)
        {
            _componentOptionsKey = _componentFilter;
            _componentOptionsDirty = false;
            _componentMatches.Clear();
            _componentMatches.AddRange(ActNumericTypeCatalog.SearchComponentTypes(_componentFilter));

            if (_componentList == null)
            {
                return;
            }

            var content = _componentList.contentContainer;
            content.Clear();
            if (_componentMatches.Count == 0)
            {
                var empty = new Label("没有匹配的组件类型（试试更短的 Type 名或清空搜索）。");
                empty.name = "ActNumericComponentEmpty";
                empty.style.fontSize = 10f;
                empty.style.color = MutedColor;
                empty.style.whiteSpace = WhiteSpace.Normal;
                empty.style.marginTop = 4f;
                empty.style.marginBottom = 4f;
                content.Add(empty);
                return;
            }

            for (var i = 0; i < _componentMatches.Count; i++)
            {
                var optionType = _componentMatches[i];
                var button = new Button(() => SelectComponentType(optionType))
                {
                    name = "ActNumericComponentOption_" + optionType.FullName,
                    text = ActNumericTypeCatalog.DescribeComponentType(optionType),
                    tooltip = "选择组件类型 " + optionType.FullName
                };
                StyleOptionButton(button, optionType == selected);
                content.Add(button);
            }
        }

        private void RebuildFieldOptions()
        {
            _fieldOptionsKey = _fieldFilter;
            _fieldOptionsDirty = false;
            _fieldMatches.Clear();

            Type componentType = null;
            var typeOk = ActNumericFieldResolver.TryResolveComponentType(ReadString("componentTypeName"), out componentType, out _);
            if (typeOk && componentType != null)
            {
                _fieldMatches.AddRange(ActNumericTypeCatalog.SearchFields(componentType, _fieldFilter));
            }

            _fieldOptionsType = typeOk ? componentType : null;

            if (_fieldList == null)
            {
                return;
            }

            var content = _fieldList.contentContainer;
            content.Clear();
            if (!typeOk || componentType == null)
            {
                AddFieldEmpty("先选择或修正组件类型，再选择数值字段。", "ActNumericFieldEmpty");
                return;
            }

            if (_fieldMatches.Count == 0)
            {
                var all = ActNumericTypeCatalog.GetNumericFields(componentType);
                AddFieldEmpty(all.Count == 0
                        ? "该组件类型没有可用的数值字段（仅支持 float / int / double 的 public 或 [SerializeField] 实例字段，不含 static/只读/const）。"
                        : "没有匹配的数值字段（当前筛选：“" + _fieldFilter.Trim() + "”）。",
                    "ActNumericFieldEmpty");
                return;
            }

            var selectedName = ReadString("fieldName");
            var selectedDeclaring = ReadString("fieldDeclaringTypeName");
            for (var i = 0; i < _fieldMatches.Count; i++)
            {
                var descriptor = _fieldMatches[i];
                var button = new Button(() => SelectField(descriptor.Name, descriptor.DeclaringTypeName))
                {
                    name = "ActNumericFieldOption_" + descriptor.DeclaringTypeName + "." + descriptor.Name,
                    text = descriptor.DisplayLabel,
                    tooltip = "选择字段 " + descriptor.DeclaringTypeName + "." + descriptor.Name + "（" + descriptor.TypeName + "）"
                };
                var selected = string.Equals(descriptor.Name, selectedName, StringComparison.Ordinal) &&
                               (selectedDeclaring.Length == 0 ||
                                string.Equals(descriptor.DeclaringTypeName, selectedDeclaring, StringComparison.Ordinal));
                StyleOptionButton(button, selected);
                content.Add(button);
            }
        }

        private void AddFieldEmpty(string text, string name)
        {
            var empty = new Label(text);
            empty.name = name;
            empty.style.fontSize = 10f;
            empty.style.color = MutedColor;
            empty.style.whiteSpace = WhiteSpace.Normal;
            empty.style.marginTop = 3f;
            empty.style.marginBottom = 3f;
            empty.style.marginLeft = 3f;
            empty.style.marginRight = 3f;
            _fieldList.contentContainer.Add(empty);
        }
    }
}
