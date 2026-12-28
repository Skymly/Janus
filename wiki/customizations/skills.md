# 按需加载 Skill
> skill|SKILL.md|技能

Skill 提供工作方法，而不是新的执行权限。

## 放置

全局定义放在数据目录的 customizations/skills/名称/SKILL.md，项目定义放在工作区 .janus/skills/名称/SKILL.md。文件头提供 name 和 description。

## 使用

通过输入区的技能选择器或 /skill 明确选择。模型先看到有限索引，按需读取正文与资源。即使技能要求运行命令，在 Ask 下仍然不能执行。
