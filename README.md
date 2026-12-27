# HDR Peak Lock

Windows 笔记本内屏 HDR 峰值校准工具。以 DXGI 报告的 MaxLuminance 为反馈，通过调整 SDR 白电平，让报告值接近 EDID 提供的 HDR 内容峰值或手动指定的目标。它无法测量面板实际发光亮度，也不会修改背光、EDID 或颜色配置文件。

## 使用

Windows x64 NativeAOT 发布版只需 HDRPeakLock.exe，无需安装 .NET 桌面运行时。双击 `artifacts/win-x64/HDRPeakLock.exe` 打开面板，默认只读。也可以在项目根目录执行以下命令。

```powershell
.\artifacts\win-x64\HDRPeakLock.exe --watch
```

**--watch 会直接授权本次运行自动写入 SDR 白电平**，不弹确认框，不显示主窗口。等待两次稳定读数后按 EDID 校准。它在当前登录会话中运行，单独运行该命令不会更改开机自启设置。已有实例时新进程以退出码 3 结束，不切换原实例的模式。未知参数返回 2。

主窗口和托盘菜单跟随 Windows 应用的浅色或深色模式，运行时切换无需重启。高对比度模式优先使用系统配色。旧版 Windows 若不支持深色菜单，会保留系统默认菜单样式。

托盘图标上排青色数字表示系统亮度，下排金色数字表示 Windows「HDR 内容亮度」滑块值。两排均为 0–100，不显示百分号。下排按（SDR 白电平 nits − 80）÷ 4 四舍五入。横线表示无读数或 HDR 已关闭。悬停可查看精确读数、SDR 白电平和状态。数字配色参考 [HWiNFO 的传感器托盘设计](https://www.hwinfo.com/forum/threads/background-tray-color.392/)。

- **开机自启（后台自动校准）** 右键托盘图标勾选后，当前用户下次登录 Windows 时会以 `--watch` 启动，直接按 EDID 自动校准，只显示托盘图标。取消勾选会移除启动项。这项设置不改变当前会话的校准状态。程序路径写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `HDRPeakLock`，移动程序后请在新位置重新勾选。若在 Windows 启动应用中禁用了该项目，需在那里重新启用。
- **立即校准** 在确认后执行一次。可勾选自定义目标，输入 80 至 10000 nits 的整数。
- **启用自动校准** 需要另外确认。默认每 2 秒轮询一次，连续两次系统亮度相同后校准。写入后等待 300 毫秒回读，最后再等待 300 毫秒复核。校准时重新获取内屏的 DXGI 输出。
- **立即响应** 可在主窗口或托盘右键菜单勾选，默认关闭。选择保存在当前用户的 HKCU\Software\HDRPeakLock 下，重启及 --watch 沿用此设置。该开关不会开启自动写入。勾选后，收到 WmiMonitorBrightnessEvent 即采样，亮度改变时直接启动校准。按住鼠标左键或右键时暂缓自动采样和校准，松开后处理最新亮度。按内屏当前刷新率合并连续事件，间隔为 1000 ÷ Hz 毫秒（240 Hz 约 4.17 毫秒，刷新率未知时按 60 Hz）。同一帧内的后续通知只保留一次补采样，繁忙时等当前任务结束再读最新状态。校准后约 250 毫秒复查延迟更新的 DXGI 峰值。首次启动和轮询检测到的变化仍需两次稳定读数。保留每 2 秒一次的轮询，用于漏报、订阅失败和 HDR 状态变化。同一稳定状态不反复重试。手动校准或修改目标前先暂停自动模式。
- **收至托盘** 或最小化后继续监听。双击托盘图标打开面板，右键可控制校准或退出。关闭窗口即退出。
- **恢复初始值** 恢复本次运行中首次成功修改前的 SDR 白电平。成功校准的结果不会随退出自动撤销，退出后程序不保留恢复记录。强制结束进程或系统异常可能中断回滚。
- **只读诊断** 在 PowerShell 执行 `& .\artifacts\win-x64\HDRPeakLock.exe --status | Out-String` 输出 JSON。Peak、EdidPeak 和 WhiteNits 的单位均为 nits。RefreshHz 为活动内屏的配置刷新率，0 表示未知。

## 算法与边界

只允许唯一、非复制模式的活动内屏。通过 QueryDisplayConfig 取得内屏目标的适配器 LUID，再用 EnumAdapterByLuid 定位显卡，只在该卡上匹配输出。混合模式和独显直连都按实际连接关系选择，`--status` 的 `Adapter` 字段可查看结果。复用 DXGI 工厂和输出接口，每次重新读取 GetDesc1，工厂失效、显示器切换或恢复唤醒时重新绑定。若无法匹配，不遍历其他显卡。WMI 亮度缺失时仍可手动校准。自动模式在输出身份或所用 EDID 目标变化时暂停。

定向查询不能保证独显一直休眠。一次混合显卡测试中，内屏由 Intel 核显驱动，连续只读查询时 NVIDIA 设备保持 D3。释放 DXGI 对象后单独调用 DisplayConfigSetDeviceInfo 修改白电平，仍观测到独显从 D3 进入 D0。此观察未定位到具体的驱动或系统组件。

解析注册表 EDID 中的 CTA 及 DisplayID 内嵌 CTA HDR 静态元数据，按 50 × 2^(CV/32) 解码。若声明的扩展块多于可读取数量，显示“扩展块不全”，使用已读且通过校验的块。数据损坏、缺少峰值或已读峰值冲突时需手动指定目标。

±1% 只用于标记是否达标。按输出、系统亮度和目标缓存本次会话的结果。普通模式、立即响应和手动校准共用同一套比例估算、插值与二分搜索逻辑，最多探测 8 次。在 80–480 nits 内比较初始值和所有有效采样的绝对峰值误差，估算偏差小于半个白电平步长时停止。必要时重新写入最佳值并复核，即使超出 ±1% 也保留最接近的有效结果。只有取消、亮度发生变化、读写异常或峰值响应异常等情况才尝试恢复本轮初始值。若内屏断开、HDR 关闭或系统拒绝写入，恢复可能失败，工具会暂停自动模式并提示原值。

立即响应只改变触发时机。两种模式都在后台线程重新获取内屏 DXGI 输出，每次探测写入后等待 300 毫秒回读，最后再等 300 毫秒复核最佳值。复核通过才缓存结果。面板上的校准耗时包括等待和复核，不包括事件传递或轮询等待。

为减少连续写入引起的桌面停顿，写入时会在后台检查 DwmFlush 响应。写入调用或两次桌面刷新等待达到 250 ms 时，自动校准进入 5 秒冷却期。期间继续监听亮度，冷却结束后只处理最新的稳定亮度，无需手动重新启用。此措施不能阻止单次系统调用引起的卡顿。

白电平写入依赖未公开的 DisplayConfigSetDeviceInfo 请求 -18，可能受系统或驱动更新影响。SDR 内容亮度会随之变化。显示驱动及 HDR 校准配置文件可能影响反馈值，本版不检测或管理 ICC。

## 本机验证

SDC420B 内屏，系统亮度 100%，HDR 开启。EDID 声明两个扩展块，注册表只提供一个，WMI 也无法读取第二块。已读块中的目标为 1107.13 nits。

| SDR 白电平 | DXGI 峰值 |
| --- | --- |
| 480 nits | 1062.89 nits |
| 440 nits | 974.31 nits |
| 恢复到 480 nits | 1062.89 nits |

这两个采样点符合正比关系。按此比例推算约需 500 nits，超过当前限制。

240 Hz 下启用立即响应，系统亮度从 100% 降至 85% 后，白电平自动调至 342.96 nits，DXGI 峰值 1107.05 nits，校准耗时 635.7 毫秒。恢复 100% 后白电平回到 480 nits，校准耗时 630.3 毫秒。两次在约 1 秒后的首次采样中均已看到目标白电平。这里只验证了系统报告值，未测量面板物理响应。

单独绕过应用范围检查，直接调用 DisplayConfigSetDeviceInfo 请求 -18，finalValue=1。原始值 6000（480 nits）成功，6001（480.08 nits）及 6250（500 nits）都返回 Win32 错误 87。该边界只在本机当前配置上验证过。两轮边界测试前后均为 454 nits，DXGI 峰值 1005.31 nits。

## 构建和测试

构建需要 .NET 11 SDK、Visual Studio 的 C++ 桌面开发工作负载和 Windows SDK。主程序使用原生 Win32 窗口和托盘、直接 COM 调用及 JSON 源生成。测试使用模拟读写，不修改系统显示设置。

```powershell
dotnet build -c Release
dotnet run --project tests -c Release
dotnet publish src -c Release -o artifacts/win-x64
```

在接有唯一活动内屏的机器上可运行 `dotnet run --project tests -c Release -- --display`，额外只读验证显卡匹配、并发采样和显示变更后的重新绑定。

## 参考

- [Microsoft 的 SDR 白电平结构说明](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_sdr_white_level)
- [set_maxtml 的白电平请求示例](https://github.com/ledoge/set_maxtml/blob/master/main_sdrwhite.c)
- [LaptopTrueHDR](https://github.com/spiwar/LaptopTrueHDR)
