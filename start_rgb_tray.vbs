Set WshShell = CreateObject("WScript.Shell")
Set FSO = CreateObject("Scripting.FileSystemObject")
DirPath = FSO.GetParentFolderName(WScript.ScriptFullName)
WshShell.Run """" & DirPath & "\RgbControlTool.exe"" tray", 0, False
