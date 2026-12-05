@echo off
setlocal
cd /d "%~dp0"
set "LOG=%~dp0_build_auto.log"
set "MSB=C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\amd64\MSBuild.exe"
set "SLN=%~dp0gms265.Launcher.sln"
set "OUT=%~dp0bin\Release\TMS284 Launcher.exe"

echo [1] MSB=%MSB% > "%LOG%"
if not exist "%MSB%" ( echo [FATAL] msbuild missing >> "%LOG%" & exit /b 2 )
if not exist "%SLN%" ( echo [FATAL] sln missing >> "%LOG%" & exit /b 3 )

echo [2] rebuilding... >> "%LOG%"
"%MSB%" "%SLN%" /t:Rebuild /p:Configuration=Release /verbosity:minimal /nologo >> "%LOG%" 2>&1
echo [3] msbuild exit=%ERRORLEVEL% >> "%LOG%"

if not exist "%OUT%" ( echo [FATAL] no output >> "%LOG%" & exit /b 4 )
for %%F in ("%OUT%") do echo [4] size=%%~zF stamp=%%~tF >> "%LOG%"

copy /Y "%OUT%" "D:\TMS283\284\TMS284 Launcher.exe" >> "%LOG%" 2>&1
echo [5] deployed=yes >> "%LOG%"
endlocal
exit /b 0
