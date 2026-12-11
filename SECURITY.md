# 安全策略 · Security policy

## 报告漏洞

请不要在公开 Issue 里写漏洞细节，用 [GitHub 私下报告漏洞](https://github.com/Kukutx/ai-native-platform/security/advisories/new)（Security → Report a vulnerability）。请写清测试的提交、部署方式（本地、Docker 镜像或 compose）、复现步骤和影响，例如跨工作空间读到别的租户的数据、绕过功能权限或审批直接执行高风险动作、经由对话或 MCP 让智能体执行未授权的操作，或泄露模型密钥。

这是个人维护的实验项目，会尽快确认和修复，但不承诺固定的响应时间。只维护 `main` 分支的最新代码。

## Reporting a vulnerability

Please do not post vulnerability details in a public issue. Use [GitHub's private vulnerability reporting](https://github.com/Kukutx/ai-native-platform/security/advisories/new) (Security → Report a vulnerability). Include the commit you tested, how you ran it (locally, the Docker image or compose), the steps to reproduce and the impact, for example reading another tenant's data across workspaces, running a high-risk action without the required permission or approval, getting an agent to act without authorization through chat or MCP, or leaking a model API key.

This is a personally maintained experimental project. Reports are acknowledged as soon as possible, without a guaranteed response time. Only the latest code on `main` is maintained.
