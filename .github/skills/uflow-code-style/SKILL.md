---
name: uflow-code-style
argument-hint: '<file-or-symbol> [implementation-goal]'
description: 'Use when: 为 Unity/C# 代码新增功能、重构模块、设计系统结构、优化性能、补充鲁棒性与安全防护或统一代码风格；apply a modular, defensive, low-allocation Unity/C# coding style with clear layering and lifecycle ownership.'
user-invocable: true
disable-model-invocation: false
---

# Modular Unity/C# Engineering Style

目标项目已有命名空间、公共 API、程序集边界和生命周期约定优先。缩进（4 空格）与命名规则（`I` 前缀接口、PascalCase 类型/成员、`_camelCase` 私有字段）由 `Assets/UFlowFramework/.editorconfig` 强制，Runtime/Editor 隔离由 `UFlow.asmdef` / `UFlow.Editor.asmdef` 强制。

## 架构与分层

```text
Contract / Interface → Core / Base (纯 C#) → Application / Manager → Adapter (Unity/第三方)
```

- 可替换后端通过接口隔离，公共契约不泄漏插件专属类型。
- 需要场景对象/生命周期用 `MonoBehaviour`；纯逻辑/算法用普通 C# 类；需编辑器序列化配置用 `ScriptableObject`；优先 Composition Root 而非随意单例。
- 对称操作（获取/释放、注册/注销、开始/结束、`OnEnable`/`OnDisable`）成对相邻放置。
- 成员顺序：常量 → 嵌套类型 → 序列化字段 → 私有字段 → 公共属性 → 构造/Unity 生命周期 → 接口实现 → 初始化/释放 → 公共 API → 私有辅助。
- 旧 public API、序列化字段和外部协议名称不直接重命名；必要时新增兼容包装。

## 生命周期、状态与资源

- `Awake` 做自身注册与最小初始化；`Start` 做依赖就绪后初始化；`OnDestroy`/`Dispose` 幂等释放所有权内资源（订阅、协程、任务、Job、NativeContainer、流、句柄）。
- 初始化成功标志仅在所有必需依赖成功后置位；失败时回滚部分状态。
- 异步/回调执行前校验 owner、cancellation token、版本号或 Unity 对象是否已销毁。
- 事件优先强类型；触发期间遍历快照或双集合，不直接修改集合；明确监听器异常隔离或传播策略，不静默吞掉。
- 状态机分离编排器、上下文、状态与转换；`switch` 显式覆盖枚举并用 `default` 抛 `ArgumentOutOfRangeException`；防止转换重入。
- 对象池归还前必须清理监听、句柄、Unity 引用和临时上下文；缓存必须定义容量、淘汰、失效与失败策略。

## 鲁棒性与安全

- Public API 校验 null、空串、非法枚举、索引/长度/容量/超时和状态；计算容量/偏移防整数溢出（必要时 `checked`）。
- 仅可忽略输入可静默早返回；配置损坏、依赖缺失、权限不足或初始化失败必须显式返回错误、记录日志或抛明确异常。
- 异常仅用于异常路径，正常分支用 `bool`/`Try...`/结果对象；禁止空 `catch`，日志和异常消息严禁泄漏密钥、Token、密码或个人数据。
- 文件路径须规范化并校验允许目录防路径穿越；网络请求设超时、取消、重试上限与退避（区分幂等性）。
- 反序列化前限制大小、版本、深度、集合长度与允许类型，禁止对不可信数据开放任意类型反射；持久化写入采用临时文件+刷新+原子替换，迁移失败不覆盖原数据。
- 加密使用标准库与模式，不硬编码密钥，始终使用实际写入长度而非整个 rented buffer。

## 性能与 Editor 工具

- 优化顺序：删死代码与重复计算 → 减热路径分配/LINQ/反射/装箱 → 同步热路径用 `Span<T>`/`ReadOnlySpan<T>`/`ref`（`Span` 不跨异步/帧） → 复用对象池 → 仅在严格上限时用 `stackalloc`。
- Editor 修改资产按需使用 Undo、脏标记、保存和重绘；生成代码/构建工具须校验输入、输出路径、覆盖策略与失败回滚。
- Public API 优先使用中英文 XML 注释（中文在前），写明用途、前置条件、所有权、生命周期、线程与性能约束。

