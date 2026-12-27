<img src="resources/exile.png" width="96" alt="Exile logo">

# Exile

A **free, open-source uninstaller for Windows**: it removes a program, then what it left behind, and can stop it from coming back.

- One small file (`Exile.exe`, under 1 MB). It installs itself in one click, without administrator rights.
- No ads, no account, **no telemetry**. The only network access is an optional, anonymous check for new versions (see [Updates](#updates)).
- Opens without administrator rights: Windows only asks when an action needs them.
- What you clean goes to a **quarantine** first, so that a mistake can be undone.
- 12 languages, 4 themes.

## Install

### Download

1. Open the [**latest release**](https://github.com/Skyarz31/exile/releases/latest).
2. Under **Assets**, download **`Exile.exe`**.
3. Double-click `Exile.exe`.
4. The first time, Exile shows where it will be installed (`C:\Users\<you>\AppData\Local\Programs\Exile` unless you choose another folder). Click **Install**: you can then empty your Downloads folder. **Use without installing** keeps it where it is.
5. **If Windows SmartScreen shows "Windows protected your PC":** the file is not code-signed. Click **More info**, then **Run anyway**.

**Optional: check your download.** Each release has a `SHA256SUMS.txt` file. In PowerShell, from the folder that contains the exe:

```powershell
Get-FileHash .\Exile.exe -Algorithm SHA256
```

The hash printed must match the one in `SHA256SUMS.txt`.

### Or build it yourself

You do not need to download a compiler: the one that ships with Windows is used.

1. **Get the code.** Either [download the ZIP](https://github.com/Skyarz31/exile/archive/refs/heads/main.zip) and unzip it, or:
   ```powershell
   git clone https://github.com/Skyarz31/exile.git
   cd exile
   ```
2. **Open PowerShell in that folder** (in File Explorer: click the address bar, type `powershell`, press Enter).
3. **Build:**
   ```powershell
   powershell -ExecutionPolicy Bypass -File build.ps1
   ```
   This creates `Exile.exe` in the project folder. If an older copy is open, it is renamed to `Exile.exe.old`.
4. **Start it:** double-click `Exile.exe`.

### Requirements

Windows 10 or Windows 11, 64-bit. .NET Framework 4.8, which is part of Windows.

### Remove Exile

1. In **Quarantine**, empty what you no longer need (or put it back).
2. In **Settings → Blocked programs**, unblock what you want to be able to open again.
3. Delete the shortcuts, `Exile.exe`, `settings.ini` and the `Exile-Data` folder next to it (all in the folder chosen at installation). If the exe is in Program Files, those two are in `%LocalAppData%\Exile`.

## What it does

| Page | What you can do |
| --- | --- |
| **Programs** | Desktop programs, Microsoft Store apps, Steam and Epic games, and "orphan" folders that have no uninstaller. Broken entries (uninstaller gone) have their own filter. Search, sort by size or last use, export to CSV. Uninstall one or several, force the removal when the uninstaller is broken, block a program, move one or several to another drive and back. |
| **Disk space** | Folder by folder, or the biggest files. **Make room**: say how much you need, and see where to start: caches Windows rebuilds, the quarantine, then big programs you use the least. |
| **Startup** | Turn off what starts with Windows (programs, Store apps, scheduled tasks), or remove an entry. A second tab lists the services of other programs that start on their own. |
| **Quarantine** | Put back or empty what you cleaned, open the journal. |
| **Install monitor** | Compares the system before and after an installation, so that everything can be found when you uninstall. |
| **Settings** | Theme, language, interface size, restore point, silent uninstall, blocked programs, administrator rights, versions. |

Before each uninstall, Exile shows the free space on the drive now and afterwards.

**Find by window:** hold the pointer button in the toolbar, drag it onto any window and release: the program that owns the window is selected.

**Shortcuts:** `Ctrl+F` search, `F5` refresh, `Delete` uninstall (or quarantine in Disk space), `Shift+F10` menu of a row, `Ctrl+1` to `Ctrl+6` change page, `Backspace` go up one folder (Disk space).

**Languages:** Français, English, Español, Português (Brasil), Deutsch, Italiano, Русский, Polski, Türkçe, 한국어, 简体中文, 繁體中文. Exile picks the language of Windows; change it in **Settings → Appearance**.

### Block Microsoft Edge, or any program that keeps coming back

**Settings → Blocked programs → Block Microsoft Edge**, one confirmation, and Exile does the rest:

- **Edge is uninstalled** if it is installed. Edge's own uninstaller is tried first. It often refuses, so Exile then removes Edge by force: its program folder, shortcuts, service and registry entries (saved first). Your favorites and passwords stay in your Windows account folder.
- Edge no longer opens, even if Windows installs it again.
- Its installer is told not to install it.
- **WebView2 is left alone**: many other apps need it.

For another program: right-click it in the list → **Block**. A Store app that you block is not put back by a big Windows update.

Good to know:

- You can unblock at any time in Settings. Edge then has to be installed again by hand; for any other program, blocking deletes nothing.
- Export the favorites and passwords that you only have in Edge before you block it.
- Exile refuses to block Edge if it is your only browser, and warns you if it is your default one.
- Links that Windows forces into Edge (some widgets and search results), and web apps installed with Edge, do nothing while it is blocked.
- How it works: a documented Windows setting (`Image File Execution Options`) starts a small Windows tool that closes at once instead of the program. A program with a common file name (`Launcher.exe`) is blocked by its full path, so that others are not affected.

### Administrator rights

Exile opens as a normal program. When an action needs more (uninstalling, cleaning, moving, blocking), Windows asks for permission once, and Exile reopens on the confirmation you were about to see. Nothing is removed before you confirm it there.

If you prefer to be asked at the start, turn on **Settings → Administrator rights → Always start as administrator**. Exile can then also measure the folders that Windows hides from ordinary programs.

### Looking for leftovers

After each uninstall, Exile searches for what the program left behind: folders (Program Files, ProgramData, AppData, Temp, Documents), shortcuts, registry keys (`SOFTWARE`, `Uninstall`, `Run`, `App Paths`), services and scheduled tasks. Each leftover gets a **confidence score**:

- **Safe** (ticked by default): same name, or points to the install folder.
- **Probable** and **Doubtful** (unticked): check them yourself (for example game saves in Documents are always "Doubtful").

Safeguards:

- Nothing is proposed while the program is still installed (unless you ask for a forced removal).
- Never the folders or keys of another installed program, and never system folders.
- A folder whose name has nothing to do with the program, or that was only guessed, is shown but never ticked.
- By default files go to a **quarantine** (a hidden `Exile-Quarantine` folder at the root of each drive).
- What a program still has open is moved or deleted by Windows at the next restart, and Exile tells you so.
- Every registry key, service and scheduled task is **exported** (`.reg` / `.xml`) before it is deleted: no backup, no deletion.
- **Simulate** changes nothing and writes on each line what would happen.
- A **journal** is written to `Exile-Data\journal.log`.

Disk space is only really freed when you **empty** the quarantine. You can also choose to delete files for good, without quarantine.

### Cleaning caches

*Make room* can delete graphics caches, temporary files and crash reports. The list of folders is fixed, and only what has not changed for 7 days is removed. These files are deleted for good, not quarantined: Windows and the games recreate what they need.

## Updates

- The version is written at the bottom left, next to **Settings**. When a newer one exists it becomes a colored **↑ x.y.z**. Click it to open the **Versions** window: every published version, its notes, and **Update now**, **Reinstall** or **Go back to it**.
- **Nothing is downloaded or installed without your click.**
- The automatic check is **one anonymous request to `api.github.com`, at most every 12 hours**, with nothing that identifies your computer. Turn it off in **Settings → About**; **Check now** stays available.
- Before replacing anything, Exile checks that the file comes from this repository, over https from a GitHub host, that it has the **published size and SHA-256**, and that it is a Windows program reporting **the right version**. If any check fails, nothing is replaced. The previous exe is kept as `Exile.exe.old` until the next start.

## Known limits

- The program is not code-signed, so SmartScreen warns about it at first.
- Windows only allows one restore point every 24 hours, and only if System Protection is on.
- Windows only knows the last use of programs opened from the desktop, the Start menu or Steam.
- Removing leftovers is never certain: read the list, and keep the quarantine for a few days.

## For developers

### Tests

```powershell
powershell -ExecutionPolicy Bypass -File tests\run.ps1
```

No administrator rights and no network needed. The tests create a fake program with a unique name, uninstall it, clean, restore and move it, and click through the real windows. Add `-Screens` to photograph every page, in every theme and language.

### Translations

English and French are side by side in the code. The other languages are in `lang\<code>.txt`, one line per text: `English<TAB>translation`. A missing text is shown in English. To see what is missing (needs Node.js):

```powershell
node tools\lang.js
```

### Publish a version

1. Change `App.Version` in `app\MainWindow.cs`.
2. Write `release-notes\<version>\en.md` (required) and `fr.md`.
3. Commit, then push a tag with the same number:
   ```powershell
   git tag v0.9.0
   git push origin v0.9.0
   ```

GitHub Actions then runs the tests, builds `Exile.exe` and publishes it with `SHA256SUMS.txt` and `release-notes.json`. To check that everything builds without publishing, start the **Release** workflow by hand.

The logo is drawn by `tools\logo\make_logo.py`.

### C++ version (experimental)

`src\` holds another version of the app, in C++ with Dear ImGui. It is at **step 1 of 7**: it only lists the installed programs, read-only. It needs **Visual Studio 2022** (Desktop development with C++) and **vcpkg** (`VCPKG_ROOT` set):

```powershell
cmake --preset vs2022
cmake --build --preset release
```

Result: `build\Release\Exile.exe`.

## License

MIT, see [LICENSE](LICENSE). The look (palettes, styles, layout) comes from [Wander](https://github.com/Skyarz31/wander), and the update system from [Terminus](https://github.com/Skyarz31/Terminus), two other MIT projects by the same author.
