echo $PSScriptRoot

Remove-Item $PSScriptRoot\..\QuickLook.Plugin.WavLabelViewer.qlplugin -ErrorAction SilentlyContinue

$files = Get-ChildItem -Path $PSScriptRoot\..\bin\Release\ -Exclude *.pdb,*.xml
Compress-Archive $files $PSScriptRoot\..\QuickLook.Plugin.WavLabelViewer.zip
Move-Item $PSScriptRoot\..\QuickLook.Plugin.WavLabelViewer.zip $PSScriptRoot\..\QuickLook.Plugin.WavLabelViewer.qlplugin