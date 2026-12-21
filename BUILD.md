# 构建说明 / Build notes

请先按 README 编译核心模块。以下为发行构建额外输入。干净检出不含正版客户端、工具缓存、账号或存档。Windows x64，使用 NTFS，在仓库根目录运行 PowerShell 7。保留源文件字节和原始换行，脚本会校验输入哈希。

Build the core targets in README first. The release pipeline additionally needs local inputs below. A checkout excludes the retail game, build caches, accounts and saves. Use PowerShell 7 on NTFS from the repository root. Keep original bytes and line endings for pinned inputs.

1. Git, Visual Studio 2022 C++ x64, Windows SDK, CMake 3.24+, .NET SDK 10 (runtime packs 10.0.16), Python 3.14 x64. Restore packages from NuGet.org.
2. Check out [CDMP 0.5.115](https://github.com/itschaoticdev/cdmp/tree/2371474f65b2571739c75b9e3cb29c81d6bd273e) under .work/cdmp-4090 with core.autocrlf=false. Populate .work/cdmp-public-build/_deps with upstream Git checkouts imgui-src, safetyhook-src, zydis-src and zydis-src/dependencies/zycore. See the exact commit pins in coop/HostKit/build.ps1. Use the upstream CMake configuration to populate its dependency cache.
3. Place Ultimate ASI Loader 9.7.4 x64 winmm.dll in coop/GameKit and ServerData/ModClient/bin64. Copy vendor/Loader-LICENSE.txt to ServerData/ModClient/Ultimate-ASI-Loader-LICENSE.txt. Use a separate licensed build 4090 under Client. Do not publish these directories.
4. Run the appropriate kit build below. Locally rebuilt binaries may differ from release hashes. Review changes, verify the ABI and regenerate receipts and matching pins before redistributing. Do not disable integrity checks.

### 客户端 / Player

请将 DMM 5.6.5 和 CCE Barber 9.1.51 的原始发行 ZIP 分别放入 vendor/DMM.zip 和 vendor/CCE.zip。构建时校验哈希。

Supply the original DMM 5.6.5 and CCE Barber 9.1.51 archives as vendor/DMM.zip and vendor/CCE.zip. The setup builder verifies their hashes.

完整安装包依赖固定版本的 Python 嵌入式运行时和 Conda 库。常规 pip 安装的文件可能无法通过校验。原生插件可按 README 独立编译。

Place python-3.14.11-embed-amd64.zip under .work/host-deploy-runtime. Use a Windows Conda Python prefix with cryptography 50.0.0, cffi 2.1.1, pycparser 3.0 and OpenSSL 3.5.7. tools/package_mod_runtime.py checks the precise RECORD, library and license digests. Generic pip wheels may differ. The installer uses the Windows .NET Framework 4.x compiler. Build native code separately per README if only the plugin is needed.

~~~powershell
git clone https://github.com/geonuz/crimson-desert-save-editor .work/CDSE-source
git -C .work/CDSE-source checkout 1cdab71219ef4f41cba3f5887253f49f8054c925
pwsh -File coop/HostKit/build.ps1 -Target Guest
pwsh -File coop/publish.ps1 -ClientOnly
$env:COOP_SETUP_TEST='1'
pwsh -File coop/Setup/build.ps1
python -B -m unittest discover -s tests
~~~

Outputs under dist/Coop are Client/CrimsonCoop.asi and CrimsonMultiPlayer-4090-DMM-Setup.exe.

0.2.2 营地测试版编译时需添加 CMake 参数 `-DCOOP_CAMP_TRACE=ON`。

For the 0.2.2 camp test build, configure CMake with `-DCOOP_CAMP_TRACE=ON`.

### v0.2.2-4090 · NewWorld

本次 0.2.2 安装器沿用 R2 文件名，包含清空待同步进度、默认服任务迁移和新模板摘要。原始 DMM 安装器源码见提交 `d5356a0`，迁移前的 R2 见 `98f360d`。安装器不含存档或 DLC。

The updated 0.2.2 installer retains the R2 filename and includes pending progress archiving, default-server quest migration and the new starter checksum. See commit `d5356a0` for the original DMM setup and `98f360d` for R2 before migration. Installers contain no saves or DLC.
