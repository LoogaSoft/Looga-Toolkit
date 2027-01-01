@echo off
rem Builds the library into the Plugins folder. Close the Unity editors that use the package first.
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -property installationPath`) do set VS=%%i
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul
cl /nologo /LD /O2 /W3 /MT "%~dp0LoogaScriptMemoryTrace.cpp" /Fo"%TEMP%\\" /Fe:"%TEMP%\LoogaScriptMemoryTrace.dll" || exit /b 1
copy /y "%TEMP%\LoogaScriptMemoryTrace.dll" "%~dp0..\Plugins\LoogaScriptMemoryTrace.dll"
