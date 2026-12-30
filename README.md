<h1 align="center">
  <img src="docs/banner.svg" width="100%" alt="NewPhoto" />
</h1>

<p align="center"><strong>自托管的 AI 图片工作台</strong></p>

<p align="center">
  <a href="docs/releases/v0.1.0-beta.2.md"><img alt="v0.1.0-beta.2" src="https://img.shields.io/badge/Release-v0.1.0--beta.2-7255c7?style=flat" /></a>
  <a href="https://github.com/AptS-2077/NewPhoto/releases"><img alt="Windows / Linux" src="https://img.shields.io/badge/Platform-Windows%20%2F%20Linux-1874ba?style=flat" /></a>
  <img alt="Rust / Leptos" src="https://img.shields.io/badge/Stack-Rust%20%2B%20Leptos-b64f32?style=flat" />
  <a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/License-MIT-16836b?style=flat" /></a>
</p>

<p align="center">
  <a href="https://github.com/AptS-2077/NewPhoto/releases"><strong>下载 NewPhoto</strong></a> ·
  <a href="#快速开始">快速开始</a> ·
  <a href="docs/guide.md#生产部署">Docker 部署</a> ·
  <a href="docs/api.md">API 文档</a> ·
  <a href="schemas/README.md">插件开发</a>
</p>

用 NewPhoto 在浏览器里输入提示词生成图片，或上传参考图继续编辑。你可以从图片记录里挑选一个版本接着改，也可以直接下载原图。

## 快速开始

1. **启动服务。** 从 [GitHub Releases](https://github.com/AptS-2077/NewPhoto/releases) 下载 Windows x64 或 Linux x64 / ARM64 版，准备好 PostgreSQL，按包内说明校验文件、配置主密钥并创建管理员。也可以在 Linux 上用 [Docker Compose 部署](docs/guide.md#生产部署)。
2. **接入模型。** 用管理员账号登录，在「模型管理」中选择入口，填写服务地址、模型名和密钥，启用模型。普通用户需要管理员分配模型后才能使用。
3. **打开「图片生成」。** 选好模型，试试下面两种方式。

| 文生图 · 从描述开始 | 图生图 · 从已有图片开始 |
| --- | --- |
| 选择支持文生图的模型。 | 选择支持图生图的模型，上传参考图或从图片记录中选取。 |
| 输入「一只戴着耳机的橘猫，扁平插画，薄荷绿背景」。 | 输入「保留橘猫的表情和姿势，把耳机换成红色」。 |
| 选择尺寸，提交任务。 | 如果模型入口支持，调整参考图强度，再提交任务。 |

> **图片存在哪里？** NewPhoto 将图片保存在自托管服务器的私有目录中。生成和编辑时，提示词及所用参考图会发送给你配置的模型服务。

## 功能

- **任务与图片记录**　查看排队进度和请求记录，下载成图，或选作下一次编辑的参考图。
- **用户与配额**　管理员创建账号、分配模型、设置月度上限，也可以只给当月追加额度。默认每人每月 100 次，失败任务退回原周期额度。
- **模型与插件**　内置 OpenAI 图片生成和编辑入口。其他接口可通过[声明式插件](schemas/README.md)映射请求和响应，支持的参数取决于具体入口。
- **中文界面**　可在明亮、暗黑和跟随系统三种主题设置之间切换。

## 部署与开发

NewPhoto 使用 Rust 和 Axum 提供服务，前端采用 Leptos 和 WebAssembly，任务队列保存在 PostgreSQL 中。当前版本支持单实例部署。

| 我想了解 | 相关文档 |
| --- | --- |
| 安装和配置 | [预编译平台包](docs/guide.md#预编译平台包) · [生产部署](docs/guide.md#生产部署) · [环境变量](docs/guide.md#配置) |
| 升级和维护 | [Beta 2 更新说明](docs/releases/v0.1.0-beta.2.md) · [备份与恢复](docs/guide.md#备份与恢复) · [升级与回滚](docs/guide.md#升级与回滚) |
| 接入图片服务 | [图生图设置](docs/guide.md#图生图) · [插件说明](schemas/README.md) · [API 文档](docs/api.md) |
| 从源码运行 | [Windows 本地开发](docs/guide.md#本地开发windows) · [示例插件与故障测试](docs/guide.md#示例插件与故障测试) · [项目结构](docs/guide.md#项目结构) |

## 许可证

NewPhoto 采用 [MIT 许可证](LICENSE)。
