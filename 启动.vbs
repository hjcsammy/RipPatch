' RipPatch windowless launcher (double-click this file).
' WScript is a GUI host, so no console window is created. The PowerShell
' launcher still handles checks, builds, error dialogs and launching the app.
Option Explicit

Dim fso, shell, folder, file, launcher, command
Set fso = CreateObject("Scripting.FileSystemObject")
Set shell = CreateObject("WScript.Shell")

Set folder = fso.GetFolder(fso.GetParentFolderName(WScript.ScriptFullName))
launcher = ""
For Each file In folder.Files
    If LCase(Right(file.Name, 4)) = ".ps1" Then
        launcher = file.Path
        Exit For
    End If
Next

If Len(launcher) = 0 Then
    MsgBox "Cannot find the RipPatch launcher script (*.ps1) next to this file.", vbCritical, "RipPatch"
    WScript.Quit 2
End If

command = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File """ & launcher & """ -Background"
shell.Run command, 0, False
