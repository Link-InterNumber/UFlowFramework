---
name: improve-it
argument-hint: '<file-or-symbol> [optimize-focus]'
description: 'Use when: 优化现有脚本而不改变 API 和行为，清理冗余、降低真实开销并改善可读性。 Optimize existing code without changing its public API or behavior.'
user-invocable: true
disable-model-invocation: false
---

# 代码优化

在用户指定范围内优化实现，保持公开 API、调用语义和兼容性；沿用现有结构、工具与风格。

## 步骤

1. 读取目标及必要的调用方、依赖和测试；确认热路径、分配及生命周期。先识别能证明的浪费，无法测量时说明依据与限制。
2. 优先删除确认无用的代码、重复判断和重复计算，再减少热点遍历、集合、装箱、闭包、LINQ 或字符串分配。仅在确有收益且兼容平台和生命周期时使用 `Span<T>`、`ReadOnlySpan<T>`、`Memory<T>`、`stackalloc` 或 `ref`。
3. 保持异常语义、求值和数据顺序、线程安全、Unity 主线程及资源生命周期。特别注意 `Pop`、`Remove` 等状态改变后的读取；不要提前执行原本仅在分支中调用的代码。
4. 保留解释意图、边界及业务流程的注释；不因暂时未使用而删除可能涉及外部调用、序列化或兼容性的枚举、配置、字段和保留分支。
5. 不为微小或未经证实的收益引入复杂度、一次性缓存、额外包装或无关排版。整理相关的对称逻辑，但不扩大改动范围。
6. 按影响验证编译、行为和边界；性能有量化要求时运行适当基准或说明无法测量。报告实际验证、收益依据、取舍和未验证部分，不把推测写成实测结果。
