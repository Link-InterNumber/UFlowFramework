# UFlow 接入参考

本参考提炼自《Agent 使用 UFlow 技术指导》，以仓库 `1.7.1` 的静态核对为背景。它提供决策与检查路径，不是当前版本可运行性的保证。下列源码和文档路径均相对 agent 在目标项目中确认的 `<UFlowRoot>`；复制技能到其他项目后，不沿用原机器路径。

## 启动与模块

从 `ApplicationLogic/SceneMainBase.cs` 核对实际启动链：创建事件入口 → 复制配置 → 初始化资源 → 创建模块 → 初始化本地化 → `onStartGame` → `ReadyForStart()`。

- 入口通常需要实现 `ReadyForStart()` 和 `GetLocalizationProvider()`；确认场景摄像机与必要引用。
- 配置文件复制完成不等于集合已准备完成；UI 单例存在也不等于 Unity `Start()` 中的页面初始化已结束。
- `ModuleManager` 自动创建普通单例和 Mono 单例时分批排序，依赖通过 `ModuleDependence` 表达；不要假定 `ModuleInitOrder` 是跨批次全局顺序。
- 自动初始化与手动 `AddModule` 的行为不同；核对 `OnInit`、静态实例赋值、`RegisterEvent` 是否由调用方承担，避免重复初始化。
- 非 Mono 模块可由管理器调度 `Execute/FixedExecute/LaterExecute`；Mono 模块使用 Unity 回调。释放时注销事件，按基类约定在 `Deinit` 清理。

## 模块选择

按需打开对应文档，再追踪其直接引用的实现。文档位于 `<UFlowRoot>/Doc/中文/`。

| 需求 | 首选系统 | 文档 |
| --- | --- | --- |
| 业务模块 | 单例基类、模块接口、依赖声明 | `6.模块框架ModuleSystem.md` |
| 资源 | `AssetUtils`、`IAssetLoader` | `2.资源加载AssetsLoading.md` |
| 页面和窗口 | `UIManager`、`UIPage`、`UIWindow` | `4.UI系统UISystem.md` |
| 通知 | `LinkEvent`、`ScopedEventBus`、`LaterEvent` | `3.事件系统EventSystem.md` |
| Excel/CSV | 生成器、配置集合 | `7.配置表工具ConfigTools.md` |
| 玩家存档 | `PlayerDataUtils` | `5.数据持久化DataPersistence.md` |
| 会话数据 | `RuntimeDataManager`、handler | `12.运行时数据RunTimeData.md` |
| 本地化 | `LocalizationManager`、`ILocalizationProvider` | `10.本地化Localization.md` |
| 对象复用 | `PoolManager`、`PoolGroup`、单类型池 | `8.对象池Pool.md` |
| 音频 | `AudioManager` 现行 Pipeline | `9.音频管理Audio.md` |
| 时间缩放与暂停 | `TimeManager`、`TimeUtils` | `11.时间工具ToolsOfGameTime.md` |
| 引导 | `GuidanceManager`、配置 provider | `13.简易引导EazyGuidance.md` |
| 红点 | `NotifyManager`、枚举分组 | `14.红点系统RedPoint.md` |
| 局部状态机 | `LinkStateMachine<T>` | `15.有限状态机FSM.md` |
| 属性修饰 | `AttributeValue<T>` | `16.可变式属性AttributeValue.md` |
| UI 列表 | `ListUpdater`、`RecycleScrollRect` | `17.UI列表更新工具ListUpdater.md` |
| 曲线 | `ProceduralCurve`、`PIDCurve`、`Bezier`、`Ease` | `18.曲线工具类CurveTools.md` |
| 分块数据与二进制 | `ChunkDataQueryer`、`BinarySerializer` | `20.数据Chunk系统DataChunkSystem.md`、`21.二进制序列化BinarySerializer.md` |
| 异步 | `AsyncManager` | `23.异步管理AsyncSystem.md` |
| 场景和步骤流 | `FlowManager`、RoadMap、Step | `24.场景流转FlowSystem.md` |
| 模态输入 | `InputStack<TKey>` 和适配器 | `25.UI中的设备输入管理UIInput.md` |
| 构建 | 编辑器构建入口 | `22.便捷打包BuildOnOneClick.md` |

逻辑、UI、表现、网络、调试和资源维护的零散工具分别从 `19a` 至 `19f` 文档定位。大部分运行时类型位于 `PowerCellStudio`，但必须读取当前声明确认命名空间。

## 资源、事件与异步所有权

- Loader：申请 `SpawnLoader` 的 owner 负责停止使用、使旧回调失效、销毁自己创建的实例并 `DeSpawnLoader`。归还 Loader 不等于底层加载取消；不要重复归还。
- 事件：相同委托配对 Add/Remove。`LaterEvent` 合并触发时可能仅保留最后参数，不用于不能丢失的逐条命令。核对 `ScopedEventBus.Clear` 是否清待派发队列，独立总线结束时由 owner Dispose。
- 异步：保存协程句柄、定时任务或 interval ID；业务结束时取消并使迟到回调失效。完成后不保留可复用的池化句柄。
- 后台任务：不得访问 Unity 对象；确认实际完成后才释放其使用的 Native 容器。管理器销毁不等于所有线程或 Job 完成。
- 对象池：区分闲置容量和借出数量；核对满池返回值及销毁策略，不假定借出对象会被统一追踪释放。

## UI 与代码生成

以 `Systems/UISystem/Base/windows/` 中当前基类为准：

- 普通窗口和虚拟窗口的事件扩展点为 `protected RegisterEvent(UIEventHost)` / `DeregisterEvent(UIEventHost)`；不要覆写 public 无参非虚入口。
- 窗口实现 `OnOpen(object data)`、`OnClose()`；按基类要求实现或覆写 `OnFocus()`。一次性初始化放 `OnInstanced()`。
- 变量控制器使用 `BindUIEvent(UIEventHost)` / `DisbindUIEvent(UIEventHost)`。反射创建要求的构造函数参数应与 `CreateCtrl` 完全一致。
- 修改生成器要覆盖旧版、普通窗口、虚拟窗口、变量控制器输出；所有注册的回调必须生成且参数类型一致。
- `UIEventHost.AddListener(InputField, ...)` 与直接 `onValueChanged` 可能具有不同触发语义，不能只为统一写法改变行为。
- 关闭、隐藏和销毁不同。默认关闭不一定释放 Loader；Page 恢复和缓存规则以实际实现为准。
- `beforeOpen` 不是完成通知；异步加载途中关闭不一定取消打开。
- 列表项 `UpdateContent` 的 holder 参数和借用 Loader 的责任需匹配当前接口。
- 变量控制器同类型重开时，检查是否重新绑定事件；不要假定接口签名正确就意味着生命周期正确。

## 配置、数据与流程

配置生成通常是：生成脚本 → 等待编译 → 生成 Data/Index 与清单 → 运行时复制 → 准备集合 → 查询 → 配对释放。检查生成模板而不是假定存在 `ConfigManager.Init()`；业务扩展放独立 partial。

配置复制路径和首次复制标记不等于完整版本更新机制。构建入口也不一定自动导配置；确认输出成功，避免打包旧数据。

区分静态配置、会话内存和玩家存档。struct 内的引用字段不自动深拷贝；运行时数据重置后可能需要重新取得容器和绑定监听。持久化迁移缺步骤时的实际行为必须检查。

`IBinaryData` 使用当前 `WriteData/ReadData` 契约。二进制字段顺序、编码、加密、分块策略及版本必须在读写端一致；改字段后验证旧数据迁移。DataChunk 不同查询路径不一定共享缓存或回调行为。

Flow 正常接入由模块系统驱动。条件转移的检测时机、`SetContextValue` 的 shared 参数、上下文建立和 RoadMap 退出/释放都需核对。步骤 `OnExit` 可能在步骤完成时发生，并不等于整个场景流程退出。输入栈是独立系统，Push/Pop 要严格后进先出，不假定与 UI Page 自动同步。

## 验证检查点

1. 核对生成代码的真实输出及基类签名，而不只检查生成器自身能否编译。
2. 根据修改覆盖首次使用、重复使用、关闭重开、重置和销毁。
3. 覆盖异步失败、owner 先结束、迟到回调和重复取消。
4. 核对对象、资源、监听与句柄的唯一 owner 及成对释放。
5. 涉及序列化时做往返和兼容性验证；涉及反射、文件路径、线程时验证目标平台。
6. 完成报告明确哪些检查实际执行、哪些仅静态核对、哪些因环境不可用尚未执行。

完整指导中的历史风险清单可辅助定位，但每次任务必须以当前源码重新判断，不能将历史缺陷永久固化为当前事实。
