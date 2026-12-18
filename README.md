# SZ Uninstaller

A free and open-source (MIT) uninstaller for Windows: no ads, no telemetry, no network connection.

It lists the installed programs (registry `HKLM` / `HKCU` / `WOW6432Node`, plus Microsoft Store apps), uninstalls them, and then looks for what they left behind.

There are two versions of the app in this repository:

| Version | Where | What you need |
| --- | --- | --- |
| **Quick version** (C# / Windows Forms) | `app\` | nothing to install: it is built with the compiler that already ships with Windows |
| **C++ version** ("long term", Dear ImGui) | `src\` | Visual Studio 2022 and vcpkg |

> The C++ version is at **step 1 of 7**: it only lists the installed programs, read-only. The quick version already includes uninstalling, leftover search and disk-space analysis.

## Install (quick version)

You do not need to install anything or download a compiler.

1. **Get the code.** Either [download the ZIP](https://github.com/Skyarz31/SZ-Uninstaller/archive/refs/heads/main.zip) and unzip it, or:
   ```powershell
   git clone https://github.com/Skyarz31/SZ-Uninstaller.git
   cd SZ-Uninstaller
   ```
2. **Open PowerShell in that folder** (in File Explorer: click the address bar, type `powershell`, press Enter).
3. **Build the program:**
   ```powershell
   powershell -ExecutionPolicy Bypass -File build.ps1
   ```
   This creates `SZUninstaller.exe` in the project folder. It uses `csc.exe` from Windows (.NET Framework 4), so nothing else is needed. If an older copy is open, it is renamed to `SZUninstaller.old.exe`: close it whenever you like.
4. **Start it:** double-click `SZUninstaller.exe`.
5. Windows shows the **UAC prompt**: click **Yes**. Administrator rights are required to uninstall programs and clean the registry.

To remove SZ Uninstaller itself, delete the folder. Its data (the journal) is in `SZ-Data\` inside that folder.

### Looking for leftovers (like Revo)

After each uninstall, the app searches for what the program left behind: folders (Program Files, ProgramData, AppData, Temp, Documents), shortcuts, registry keys (`SOFTWARE`, `Uninstall`, `Run`, `App Paths`), services and scheduled tasks. Each leftover gets a **confidence score**:

- **Safe** (ticked by default): same name, or points to the install folder.
- **Probable** and **Doubtful** (unticked): check them yourself (for example game saves in Documents are always "Doubtful").

Safeguards:

- Nothing is proposed while the program is still installed.
- Never the folders or keys of another installed program, and never system folders.
- By default files go to a **quarantine** (`<drive>\SZ-Quarantine`, restorable).
- Every registry key, service and scheduled task is **exported** (`.reg` / `.xml`) before it is deleted: no backup, no deletion.
- A **Simulate** mode changes nothing.
- A **journal** is written to `SZ-Data\journal.log`.

Disk space is only really freed when you **purge** the quarantine (tab "Leftovers and quarantine", which also lets you restore files or look for the leftovers of a program that is already gone). The disk analysis is read-only: it deletes nothing.

## Build the C++ version

### Requirements (once)

1. **Visual Studio 2022** (the free Community edition) with the **Desktop development with C++** workload and the Windows 10/11 SDK (version 10.0.19041 or newer). CMake is included.
2. **vcpkg**:
   ```powershell
   git clone https://github.com/microsoft/vcpkg C:\vcpkg
   C:\vcpkg\bootstrap-vcpkg.bat
   setx VCPKG_ROOT C:\vcpkg
   ```
   Close and reopen your terminal so that `VCPKG_ROOT` is taken into account.

### Build

From **Developer PowerShell for VS 2022**, at the root of the project:

```powershell
cmake --preset vs2022
cmake --build --preset release
```

The first `cmake --preset` downloads and builds Dear ImGui through vcpkg (a few minutes).
Result: `build\Release\SZUninstaller.exe` (a single file, no DLL next to it).

### Run

```powershell
.\build\Release\SZUninstaller.exe
```

Windows shows the UAC prompt (administrator rights are required). The settings (language) are saved in `settings.ini` next to the executable: delete that file to go back to the defaults.

## Test safely

Step 1 of the C++ version changes nothing (read-only), but get into the habit now: test in a **virtual machine** (Hyper-V, VirtualBox or VMware) running Windows 11, install a few programs in it, and **take a snapshot before each uninstall test**.

## License

MIT, see [LICENSE](LICENSE).
