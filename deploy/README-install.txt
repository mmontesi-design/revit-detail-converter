Detail Converter - installation
================================

1. Close Revit.
2. Unzip this package anywhere (for example on the Desktop).
3. Right-click "install.ps1" and choose "Run with PowerShell".
   It copies the add-in into %APPDATA%\Autodesk\Revit\Addins\2026 and \2027.
4. Start Revit. If Revit asks whether to load "Detail Converter", choose "Always Load".
5. A new ribbon tab "Detail Converter" appears.

Manual installation (if PowerShell is blocked):
  copy the content of the "2027" folder (DetailConverter.addin and the DetailConverter folder)
  into %APPDATA%\Autodesk\Revit\Addins\2027  (same for 2026).
  If Revit cannot load the add-in, right-click each .dll > Properties > "Unblock".

Settings:
  %APPDATA%\DetailConverter\mapping.json   PDF width/colour/text size -> office styles
  Documents\DetailConverter\               exported standards
