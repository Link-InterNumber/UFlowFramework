---
name: check-it
argument-hint: '<file-or-symbol>'
description: 'Use when: 只读检查脚本、类、方法或模块的目标达成、逻辑、运行风险及严重性能/内存问题。 Read-only review of a script or module; do not modify it.'
user-invocable: true
disable-model-invocation: false
---

# 脚本检查

检查用户指定的脚本、类、方法或模块是否达到目标；只报告问题，不编辑、重构或自动修复。变更差异审查可使用 `ponytail-review`，整个仓库审查可使用 `ponytail-audit`。

1. 读取目标和必要的调用方、依赖与测试；目标不明确时说明判断依据或询问用户。
2. 检查条件与边界、空引用和越界、状态与生命周期、递归和异步、资源与事件释放；仅报告明显或严重的性能和内存风险。
3. 每项给出具体位置、触发条件、后果和可执行建议，按严重程度排序。区分已确认问题与需验证的疑点；不把风格或猜测当错误。
4. 简述是否达到目标、实际检查范围和未验证内容；无明显问题时如实说明，不声称未运行的代码已通过。
