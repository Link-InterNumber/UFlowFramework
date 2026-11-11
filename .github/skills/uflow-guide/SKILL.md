---
name: uflow-guide
description: 'Use when: 使用 UFlow Framework 开发 Unity/C# 功能、接入业务模块、UIWindow/UIPage、资源加载、事件、配置、存档、本地化、对象池、异步任务、Flow 或设备输入；核对 UFlow API、生命周期、生成代码和文档一致性。Provides UFlow module selection, ownership, integration and validation guidance.'
argument-hint: '<UFlow 功能、接入需求或待排查问题>'
user-invocable: true
disable-model-invocation: false
---

# UFlow 开发指导

## 目标与适用范围

复用 UFlow 现有系统完成业务开发、接入和排错，明确初始化、更新驱动及资源释放责任。本技能是框架使用指导，不代替当前源码，也不授权扩大任务范围。

适用于已有 UFlow 的 Unity 项目。不要把本技能用于与 UFlow 无关的通用 C# 任务。

## 执行流程

1. **定位版本与范围。** 从用户指定目录、当前文件和直接引用确定框架根目录，记为 `<UFlowRoot>`。可能位于 `Assets/UFlowFramework` 或 Packages 中，不硬编码安装位置；读取 `package.json` 和相关 asmdef。未找到时说明缺少的依赖，不虚构 API。
2. **选择现有系统。** 按需阅读 [接入参考](./references/integration.md) 中的模块选择表，仅检查任务涉及的模块文档、接口、基类和直接调用方。
3. **核对当前契约。** 检查命名空间、方法签名、访问级别、泛型约束、失败路径和生命周期。历史文档及风险记录是核对线索，不能直接断言当前版本仍有相同缺陷。
4. **明确所有权。** 写清创建者、持有者、更新驱动者和释放者；区分隐藏、关闭、销毁，区分取消请求、底层完成及回调失效。共享对象由 owner 释放，借用方不清空全局状态。
5. **实施最小改动。** 优先通过业务模块、接口实现、独立 partial 扩展。生成文件的问题应核对生成模板；基类 API 改动时同时核对生成代码。只有任务要求或缺陷阻塞目标时才修改框架源码。
6. **按影响验证。** 脚本修改后检查 Unity 编译和 Console；按需覆盖重开、重置、失败、取消和迟到回调。反射、裁剪、线程或路径变化需要目标 Player 验证。文档修改检查签名、示例、相对链接和实际行为。
7. **交付。** 简述改动及原因、实际执行的验证、未验证边界。无法连接 Unity 时明确说明，不把静态检查称为运行通过。

## 强制约束

- 文档与源码不一致时按实际契约修正文档；源码缺陷单独记录，不把预期功能描述为已实现，也不为迁就旧示例改 API。
- 正常模块启动后，不再手动驱动已由 `ModuleManager` 调度的同一个模块。
- 事件订阅与注销成对，保留同一委托；池化对象、Loader 和句柄归还后不继续使用旧引用。
- 异步回调检查 owner 和请求有效性。存在 `Dispose` 或 `Cancel` 不代表能阻止所有在途操作。
- 不把结构体值复制当深拷贝，不把运行时 `doNotClear` 当持久化，也不假定二进制字段变化兼容旧数据。
- 不根据旧版本风险清单开展无关重构。阅读当前代码，区分已证实的问题、推测和未验证项。
- 保留用户已有改动，不修改无关场景、资产、生成产物或程序集配置。

## 参考与协作

- [接入参考](./references/integration.md)：启动流程、模块选型、UI 和资源所有权、生成器与验证要点。
- 若当前项目包含 `<UFlowRoot>/Doc/中文/26.Agent使用UFlow技术指导.md`，可按需查看完整背景与示例；其中版本结论仍需核对当前源码。
- 若同时提供 `uflow-code-style`、`comments-it`、`write-doc`、`check-it` 等技能，按任务选择使用；只读审查不修改代码。本技能不依赖这些技能才能导入。

## 导入与调用

将整个 `uflow-guide` 目录（含 `references`）复制到目标工作区根目录的 `.github/skills/`。个人通用安装可放到 `~/.copilot/skills/`。

当前随框架存放在 `Assets/UFlowFramework/.github/skills/`，不能假定所有 agent 会自动扫描该嵌套目录。使用前将目录放入受支持的技能发现位置，或在客户端配置技能搜索位置。

在支持技能的 agent 中调用 `/uflow-guide <任务>`，或明确要求“使用 uflow-guide 技能”。自动触发取决于客户端的技能发现和启用设置；不要声称仅创建文件就已启用。