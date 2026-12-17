# 轻屿 · 散热器接口

仅连接 Windows 已配对的飞智 BS2 Pro 蓝牙 HID（37D7:1002）。通过系统 HID 描述符确定包长，按厂商、型号和蓝牙接口筛选，不依赖飞智空间站。实时模式使用设备的临时转速指令；手动仅选已有档位，不改写档位表。灯光开关和应用颜色可能保留在底座内。

## 来源

按 [TIANLI0/THRM](https://github.com/TIANLI0/THRM) 的公开实现和样例，用 C# 重新实现 Windows 通信，参考版本 695dfb51ccdfbd31a2a6d89c53d6006086179a66。设备型号、命令、报告格式、校验、应答、灯带及示例帧分别见：

- [型号与控制](https://github.com/TIANLI0/THRM/blob/695dfb51ccdfbd31a2a6d89c53d6006086179a66/internal/device/device.go)
- [报告格式](https://github.com/TIANLI0/THRM/blob/695dfb51ccdfbd31a2a6d89c53d6006086179a66/internal/deviceproto/protocol.go) · [状态与命令](https://github.com/TIANLI0/THRM/blob/695dfb51ccdfbd31a2a6d89c53d6006086179a66/internal/deviceproto/commands.go)
- [灯光](https://github.com/TIANLI0/THRM/blob/695dfb51ccdfbd31a2a6d89c53d6006086179a66/internal/device/rgb.go) · [样例与转速范围](https://github.com/TIANLI0/THRM/blob/695dfb51ccdfbd31a2a6d89c53d6006086179a66/scripts/hid_data.md)

上限由底座上报的能力档位映射，用于限制建议目标，并非实测极限转速或电压。手动切档要求在应答之后或应答前收到匹配状态。重复更新实时转速时仅在会话开始时握手。

## 测试

在仓库根目录运行测试脚本验证协议、应答、断线和模式切换。测试默认不连接硬件。实机读取已验证，写操作仍需实机确认。

## 所引用项目许可原文

MIT License

Copyright (c) 2025 Tianli

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
