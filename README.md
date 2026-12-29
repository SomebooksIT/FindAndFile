# FindAndFile

**Find any file on your PC as you type, then copy, move, rename or clean up without leaving the window.** A two-pane file manager for Windows, in English and Italian.

[Leggi in italiano](README.it.md)

![FindAndFile showing two folders side by side](images/en.png)

## Download

**[Download FindAndFile-Setup.exe](https://github.com/SomebooksIT/FindAndFile/releases/latest/download/FindAndFile-Setup.exe)** (57 MB, free) for Windows 10 version 2004 or later, 64-bit.

1. Open the file. It is not digitally signed, so Windows may say it "protected your PC". Choose **More info**, then **Run anyway**. If Smart App Control is on, Windows may block it with no way to continue.
2. Leave the box for **Everything** checked, unless you already use it. It is the free program by voidtools that makes searches instant. Windows asks for permission only for this part.
3. FindAndFile opens with a four-point guide. Press `F1` to see it again.

To update, choose **Update** when FindAndFile tells you there is a new version, or open the new installer over the old one: tabs and settings are kept. Version 1.0.0 does not have this notice, so update it by hand once. To uninstall, use "Installed apps" in Windows Settings. Everything is removed separately, because other programs may use it.

## What it does

- **Search by name** across the whole PC, with results as you type.
- **Search inside files:** text files, plus the PDF and Office documents indexed by Windows.
- **Two panes and tabs:** keep the source on one side and the destination on the other.
- **Undo** for copy, move, rename and delete.
- **Preview** Word, Excel, PowerPoint, PDF, images and text with the `Space` bar, without opening them.
- **Largest files** and **folder sizes**, to see what is taking up space.
- **Drives** opens a separate window showing how full each drive is, its health and a chart of the heaviest folders.
- **Clean up** a folder by group: installers, archives, old files and identical copies. One of each set of copies always stays out of the list. FindAndFile never deletes anything by itself.
- **What is this file?** Right-click a file you do not recognize to see what it is for, which program it belongs to and who made it, and how certain the answer is.
- **OneDrive aware:** it does not download online-only files to show or search them, and asks before deleting them.

FindAndFile collects no data. It connects only to GitHub, about once a day, to see if there is a new version, and sends nothing about you or your files. You can turn this off in the guide (`F1`). "Search online", in "What is this file?", opens your browser only when you click it: VirusTotal receives a program's fingerprint, never the file, and for other files a web search receives the file's name. Your tabs and favorites stay in `%LOCALAPPDATA%\FindAndFile`.

## Good to know

- Closing the window hides it, so it reopens at once with `Ctrl+Alt+F`. To really exit, right-click its icon near the clock.
- Dragging works like in File Explorer: it moves on the same disk and copies to another disk. `Ctrl` always copies, `Shift` always moves.
- Delete uses the Recycle Bin. When that is not possible, for example on a USB stick, FindAndFile asks first.
- Without Everything 1.4 running, name search only covers the open folder, and folder sizes, the folder chart in "Drives" and "Largest files" are not available.

## Keyboard shortcuts

| Key | Action |
|---|---|
| `Ctrl+Alt+F` | Open FindAndFile from any program |
| `Ctrl+F` | Search by name, with Everything's syntax |
| `↓` or `Enter` in the box | Go to the results |
| `Enter` · `Ctrl+Enter` | Open · show in its folder |
| `Esc` | Close the search |
| `Tab` | Other pane |
| `Backspace` · `Alt+←` · `Alt+→` | Parent folder · back · forward |
| `Ctrl+L` · `Ctrl+R` | Edit the path · refresh |
| `Ctrl+T` · `Ctrl+W` · `Ctrl+Tab` | New tab · close · next |
| `Ctrl+D` · `Ctrl+P` | Add or remove a favorite · second pane |
| `Space` · `Ctrl+PgUp` · `Ctrl+PgDn` | Open or close the preview · scroll it |
| `F5` · `F6` | Copy · move to the other pane |
| `F2` · `F7` | Rename · new folder |
| `Del` · `Shift+Del` | Recycle Bin · delete permanently, after a confirmation |
| `Ctrl+C` · `Ctrl+X` · `Ctrl+V` | Copy · cut · paste, also to and from File Explorer |
| `Ctrl+Z` · `F1` | Undo · guide |

## Known limits

- "What is this file?" works from clues, because Windows does not record who creates files. For data left by programs the answer is often "likely" or "unknown". "Certain" means the file is in that program's folder, not that it is harmless.
- Undo does not cover operations that replaced or merged something, permanent deletions, or changes made by other programs.
- The preview does not support old `.doc`, `.xls` and `.ppt` files, password-protected files, or PDFs and images over 200 MB.
- "Clean up" looks only at files directly in the open folder, not in its subfolders.
- A folder's size is the sum of its file sizes, which can be more than the space you would free.
- Attachments dragged straight from an email program are refused: save them first.
- Files whose name ends with a space or a dot cannot be moved or deleted.
- If the PC shuts down while a folder is being copied, FindAndFile does not warn you afterwards: check the destination.
- Unexpected errors are written to `%LOCALAPPDATA%\FindAndFile\errori.txt`. The file can contain names of your files: check it before sharing it.

## Build it yourself

You need the .NET 10 SDK, plus Inno Setup 7 for the installer.

```powershell
dotnet test Scatto.slnx
pwsh tools/setup.ps1
```

The second command creates `dist\FindAndFile-Setup.exe`. Some tests are skipped when Everything is not running. In the code the app still has its first name, Scatto, and the comments are in Italian.

## License

FindAndFile is released under the [MIT license](LICENSE). The installer also contains [Everything](https://www.voidtools.com) by David Carpenter, [ripgrep](https://github.com/BurntSushi/ripgrep) by Andrew Gallant and Microsoft's .NET, each with its own license in the `licenze` folder of the installed app. FindAndFile is not affiliated with voidtools.
