@echo off
rem Builds Win11DockerTAP.dll (x64) with the Visual Studio C++ compiler.
rem Usage: build.cmd <output folder>
setlocal
set "OUT=%~1"
if "%OUT%"=="" set "OUT=%~dp0bin"
if not exist "%OUT%" mkdir "%OUT%"

set "VS="
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%i in (`call "%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
if not defined VS (
    echo error: Visual Studio C++ build tools ^(x64^) not found. 1>&2
    exit /b 1
)
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1

set "OBJ=%TEMP%\Win11DockerTAP-obj"
if not exist "%OBJ%" mkdir "%OBJ%"

rem WINRT_NO_SOURCE_LOCATION: otherwise C++/WinRT records the full path of tap.cpp (and so the
rem builder's folder names) in the DLL for its error reports.
cl /nologo /std:c++20 /EHsc /O2 /MT /W3 /permissive- /DNOMINMAX /DWIN32_LEAN_AND_MEAN /DWINRT_NO_SOURCE_LOCATION ^
   /I "%WindowsSdkDir%Include\%WindowsSDKVersion%cppwinrt" ^
   /Fo"%OBJ%\\" /LD "%~dp0tap.cpp" ^
   /link /DEF:"%~dp0Win11DockerTAP.def" /OUT:"%OUT%\Win11DockerTAP.dll" /IMPLIB:"%OBJ%\Win11DockerTAP.lib" ^
   windowsapp.lib ole32.lib oleaut32.lib user32.lib
if errorlevel 1 exit /b 1
echo built %OUT%\Win11DockerTAP.dll
