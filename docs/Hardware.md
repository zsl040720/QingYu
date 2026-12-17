# 温度读取说明

温度读取使用 Windows 和驱动已有接口独立实现，首版面向华硕 ATKACPI 和 NVIDIA 独显。

- **CPU**：只读打开华硕 ATKACPI，固定查询 CPU 温度。接口编号及状态标记参考 [G-Helper 华硕设备接口](https://github.com/seerge/g-helper/blob/ddece35f5cb3b19b46ad88db1e06d3db036f511f/app/AsusACPI.cs) 和[温度来源](https://github.com/seerge/g-helper/blob/ddece35f5cb3b19b46ad88db1e06d3db036f511f/app/HardwareControl.cs)。这是华硕报告的 CPU 温度，不代表每个核心的最高温度。读取失败时不使用通用 ACPI 热区替代。
- **独显**：此型号华硕显卡温度查询返回无效状态，改用驱动自带的 [NVML 初始化接口](https://docs.nvidia.com/deploy/nvml-api/620/api/group__nvmlInitializationAndCleanup.html) 和[显卡温度读取接口](https://docs.nvidia.com/deploy/nvml-api/620/api/group__nvmlDeviceQueries.html)。只查询第一张 NVIDIA 卡，读完即释放，关闭显卡监测后不再调用。
- **休眠**：参考 [THRM 的独显休眠处理](https://github.com/TIANLI0/THRM/blob/695dfb51ccdfbd31a2a6d89c53d6006086179a66/bridge/TempBridge/Program.cs)，通过 Windows [设备列表](https://learn.microsoft.com/en-us/windows/win32/api/cfgmgr32/nf-cfgmgr32-cm_get_device_id_listw) 和[电源状态](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/devpkey-device-powerdata)判断独显是否正在运行。非 D0 或查询失败时跳过 NVML，返回空值。独显休眠、唤醒时的行为尚未实机验证。

# 罗技鼠标电量

使用 Windows HID 接口和公开的 HID++ 2.0 只读查询独立实现，不依赖 G HUB 的进程、文件或服务。

- 046D:C54D 只表示 LIGHTSPEED 接收器，不能据此判断鼠标名称。本实现只打开该接收器的 `MI_02/COL02` 管理集合，再核对用途页 `FF00`、用途 `0002` 和 20 字节报告。多个同型号接收器时不猜目标。不打开键鼠输入接口，不修改驱动或设备配置。
- 使用 [罗技公开的 HID++ 报告格式](https://github.com/Logitech/cpg-docs/blob/master/hidpp20/README.rst)，只查询一号设备的功能索引、型号名称及电量。接收器需要发送查询报文再读取应答，仅接受设备槽、功能、函数和软件编号匹配的回包。型号来自设备名称功能，参考 [Solaar 的名称分段说明](https://github.com/pwr-Solaar/Solaar/blob/master/lib/logitech_receiver/hidpp20.py)。
- [统一电量功能 0x1004](https://openlogi.org/hidpp/features/x1004-unified-battery) 必须明确支持百分比才显示数值。放电及已满归为未充电，充电、即将充满和慢充归为充电，其余状态不作推测。可对照[岛仔 v0.6.77 的罗技接收器支持](https://github.com/Renly1994/xiaotang-daozai/blob/v0.6.77/src/bt/usb_battery_protocols.rs)。
- 调用方每 10 秒在后台线程调用一次。未检测到目标或无有效应答返回空值，电量 0% 只来自有效设备读数。首次功能查询超时会更换管理句柄和软件编号再试一次。型号取设备原文，不做别名推断。

# 外设识别依据与验证

通过 Windows 即插即用接口筛选键盘接收器、雷蛇 USB 声卡和罗技接收器。

| 页面标签 | 此型号实际识别条件 | 能说明的状态 |
| --- | --- | --- |
| VK87 | `05AC:024F`，`MI_02&COL01`，接口父节点产品名 `2.4G Wireless Receiver`，厂商集合 `FFB5:0001` | 与此型号键盘接收器特征相符；不能证明键盘已唤醒、已配对或剩余多少电量 |
| 雷蛇 USB 声卡 | `1532:0529`，音频接口 `MI_00`，总线描述 `Razer USB Sound Card` | 声卡音频接口已启动；不代表已经插入耳机、正在播放或已设为默认输出 |
| 罗技接收器 | `046D:C54D`，USB 物理节点 | 接收器已插入并启动；不代表无线鼠标已唤醒 |

VK87 是设备标签，系统只报告通用接收器名称。

## 为什么不显示键盘电量

Windows 没有在这个接收器和它的接口上公开可用的电量百分比。岛仔 0.6.77 的[接收器匹配规则](https://github.com/Renly1994/xiaotang-daozai/blob/v0.6.77/src/bt/receivers.rs#L103-L116)也把这个产品名列为普通接收器；[电量增强白名单](https://github.com/Renly1994/xiaotang-daozai/blob/v0.6.77/src/bt/receivers.rs#L469-L481)不包含它。[BatteryHub 的同接口案例](https://github.com/ferloom/Wireless-Device-Battery-Monitor/issues/310)显示相同的 `MI_02 FFB5:0001` 接口布局，未确认支持电量查询。[另一款标为 VK-87 的接收器](https://github.com/wushuai0802/myfinder-device-battery/blob/main/docs/compatibility.md)使用 `MI_03 FF60:0061`，不是此型号接口。未向设备发送任何探测指令。键盘电量返回空值，不能显示为 0%。
