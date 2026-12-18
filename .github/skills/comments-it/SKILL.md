---
name: comments-it
argument-hint: '<file-or-symbol>'
description: 'Use when: 为代码 public 类、struct、字段、属性、方法生成或补全中英文 XML 注释；generate bilingual XML documentation comments for public classes, structs, fields, properties, and methods with Chinese first and English second.'
user-invocable: true
disable-model-invocation: false
---

# XML Code Comments

## Scope

Document `public` APIs only (`class`, `struct`, `interface`, `enum`, `field`, `property`, `method`, `constructor`, `event`, `delegate`). Do not comment `private`, `protected`, `internal`, or local members unless explicitly requested.

## Format (Chinese First, English Second)

```csharp
/// <summary>
/// 中文说明。
/// English description.
/// </summary>
/// <param name="value">中文参数说明。English parameter description.</param>
/// <typeparam name="T">中文泛型类型说明。English generic type description.</typeparam>
/// <returns>中文返回值说明。English return value description.</returns>
/// <exception cref="ArgumentNullException">当参数为空时抛出。Thrown when the argument is null.</exception>
```

- Only add `<exception>` when the code explicitly throws or behavior is unambiguous.

## Rules

1. Chinese must precede English in every XML tag.
2. Describe purpose and usage preconditions, not line-by-line code restatement; never fabricate unverified behavior.
3. Keep code identifiers (class/method/param/field names) untranslated.
4. For Unity APIs, note world vs. local space, lifecycle timing, and runtime/editor differences where relevant.
5. For perf-sensitive APIs, note allocations, recursion, deferred destruction, or squared distance where applicable.
6. Preserve existing accurate comments; update inaccurate ones to match implementation without altering code logic or unrelated formatting.

