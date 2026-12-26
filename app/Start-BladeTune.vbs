' Starts BladeTune without any windows: the watcher, the recorder and the selector (Ctrl+Alt+Shift+P).
' Each one runs once only, so starting this twice does no harm.
Set sh = CreateObject("WScript.Shell")
dir = CreateObject("Scripting.FileSystemObject").GetParentFolderName(WScript.ScriptFullName)
For Each s In Array("Watcher.ps1", "Recorder.ps1")
  sh.Run "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File """ & dir & "\" & s & """", 0, False
Next
sh.Run """" & dir & "\BladeTune.exe""", 0, False
