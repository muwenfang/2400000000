# 24亿 · Unity 6（6000.6.11f1）迁移报告

- 日期：2026-12-04
- 起点：Unity 2022.3.62f1c1（manifest 包声明）
- 终点：Unity 6000.6.11f1（URP 17.6.0 / uGUI 2.6.0 / TMP 5.0.0）
- 结论：**迁移完成，编译零错误，资源零丢失**

---

## 1. 问题根因

工程处于"半升级"状态：`ProjectVersion.txt` 与 `ProjectSettings/*`、`packages-lock.json` 已被 Unity 6.6 重写，
但 `Packages/manifest.json` 仍锁定 2022 时代的包版本。结果是包解析出 URP 17.6，编译却按旧 API 进行，
全部 100% 的编译错误集中在第三方模板包：

| 报错包 | 出错文件 | 错误码 |
|---|---|---|
| com.unity.ai.navigation | NavMeshLinkEditor | CS0619 |
| com.unity.xr.legacyinputhelpers | CameraOffset | CS0619 |
| com.unity.collab-proxy | PlasticApp / FindUnityObject | CS0619 |
| com.unity.visualscripting | RuntimeCodebase | UAC0006 |

根因有两层：

1. Unity 6.6 将 `Object.GetInstanceID()` 与 `EntityId` 的隐式转换从 warning 升级为 **error（CS0619）**；
2. 新增 `UAC0005 / UAC0006` 分析器规则，禁止在编辑器代码中直接实例化/比较引擎对象。

因此任何调用这些 API 的旧版第三方包在 6.6 下必然编译失败，**用户脚本本身 0 错误**。

## 2. 处理方案

### 2.1 包裁剪（manifest.json）

保留（真正使用）：URP 17.6.0、uGUI 2.6.0、TMP 5.0.0（占位包，实现已并入 uGUI）、test-framework 1.8.0、
timeline 6.6.0、feature.2d 2.0.2、2d.sprite、2d.tilemap、ide.rider、ide.visualstudio。

移除（工程零引用 + 6.6 下无法编译）：ai.navigation、xr.legacyinputhelpers、collab-proxy、visualscripting、
ads、analytics、purchasing、ide.vscode。

删除依据：代码检索 `Assets/scripts` 对 NavMesh / VisualScripting / Advertisements / Purchasing / XR 的引用数为 0；
场景与预制体的包脚本 GUID 检索同样为 0。

另需删除 `com.unity.modules.vr`：该内置模块在 Unity 6.6 中已被引擎移除（VR 并入 XR），保留会报
`invalid dependencies`。

### 2.2 真实资源损坏修复

`Assets/prefabs/Blessing/2逢七过.asset.meta` 内含**未解决的 Git 冲突标记**（两段 `<<<<<<< HEAD`），
导致 GUID 无法被 YAML 解析，该祝福资产在场景中会变成空引用，且日志只输出一行 warning，极易漏检。

处置：保留 `e954823ca781ff740981d7d90d217769`（被 `BlessingLibrary.asset` 与 `testBlessingLib.asset` 实际引用），
丢弃无引用的 `a71b83fe2742b1345ab74c5fe48bfd19`。

### 2.3 引擎自动变更（无需人工干预）

| 变更 | 说明 |
|---|---|
| URP 资产升级 | `k_AssetVersion: 11 → 13`，新增 LightProbe/ProbeVolume 字段，自动完成 |
| emoji 文件名规范化 | `12老💰千 → 12老千`、`7许愿🆚币 → 7许愿币`，**GUID 不变**，库引用未断裂 |
| TMP GUID 稳定 | ugui 2.6.0 内 `TMP_FontAsset` 仍为 `71c1514a...`、`TextMeshProUGUI` 仍为 `f4688fdb...`，与工程字体资产/prefab 完全一致，无 Missing Script |

## 3. 验证结果

| 项目 | 结果 |
|---|---|
| 批处理退出码 | 0 |
| 编译错误 | 0（error CS / UAC 均为 0） |
| 编译产物 | `Library/ScriptAssemblies/Assembly-CSharp.dll` 已生成 |
| 脚本引用完整性 | 967 处 `m_Script` 引用，**0 Missing Script** |
| 资源引用完整性 | 10831 个 GUID（Assets 451 + PackageCache 10381），**0 Missing Asset** |
| 用户脚本数 | 60 |
| Git 冲突标记残留 | 0 |

校验工具：`.workbuddy/check_asset_integrity.py`

## 4. 后续注意事项

1. **不要再手写 `ProjectVersion.txt` 来"升级"**。正确流程是改 `manifest.json` → 用目标版本编辑器实跑一次全量导入，
   由编辑器重写 ProjectSettings 与 packages-lock，否则必然回到半升级态。
2. **新增第三方包前先确认其支持 6.6**。判断标准：包内是否还在用 `GetInstanceID()` / `EntityId` 转换。
3. 代码中禁止出现 `using Unity.VisualScripting;`（包已删除）；`using static Unity.Burst.Intrinsics.X86.Avx;` 属残留垃圾行，一并清理。
4. meta 文件提交前必须确认无冲突标记，建议纳入 pre-commit 检查。

## 5. 附：批处理执行的环境坑（复现用）

1. 必须注入 `APPDATA` / `PROGRAMDATA` / `ALLUSERSPROFILE` / `TEMP`，否则 UPM server 启动失败并报
   `Could not connect to IPC stream ... after 30.0 seconds`。
2. UPM server 与 `Temp/UnityLockfile` 是全局单例资源：其它工程（如 GameJam_Ring）开着编辑器时会抢占，
   需先关闭；锁文件残留会报 `Multiple Unity instances`，删不掉时用 `mv` 改名。
3. 不加 `-nographics` 时 bee_backend 会卡死在 ScriptAssemblies 编译且日志无任何进展；加 `-nographics` 后正常。
   首次全量重导入约 22 分钟。
