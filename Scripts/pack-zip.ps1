echo $PSScriptRoot

Remove-Item $PSScriptRoot\..\QuickLook.Plugin.WavLabelViewer.qlplugin -ErrorAction SilentlyContinue

# QuickLook runs on Windows only: drop the Linux and macOS native libraries, then the folders left empty
Get-ChildItem $PSScriptRoot\..\bin\Release\ -Recurse -Include *.so,*.dylib | Remove-Item
Get-ChildItem $PSScriptRoot\..\bin\Release\ -Directory | Where-Object { -not (Get-ChildItem $_.FullName) } | Remove-Item

$files = Get-ChildItem -Path $PSScriptRoot\..\bin\Release\ -Exclude *.pdb,*.xml
Compress-Archive $files $PSScriptRoot\..\QuickLook.Plugin.WavLabelViewer.zip
Move-Item $PSScriptRoot\..\QuickLook.Plugin.WavLabelViewer.zip $PSScriptRoot\..\QuickLook.Plugin.WavLabelViewer.qlplugin