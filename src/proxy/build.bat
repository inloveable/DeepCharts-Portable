@echo off
REM Build DeepChartsProxy with PyInstaller
cd /d "%~dp0..\..\"
set ENTRY=src\proxy\entrypoint.py
set DIST=src\proxy\dist
set MITM=proxy\mitm
set CQG=proxy\cqg

REM Clean
if exist "%DIST%\DeepChartsProxy" rmdir /s /q "%DIST%\DeepChartsProxy"
if exist build rmdir /s /q build
if exist DeepChartsProxy.spec del /q DeepChartsProxy.spec

REM Add all proxy/mitm .py files as paths + data
set PYI_EXTRA=
for %%f in (%MITM%\*.py) do (
    if "%%~nxf" NEQ "test_*" if "%%~nxf" NEQ "tls_*" (
        set PYI_EXTRA=!PYI_EXTRA! --add-data "%%f;proxy/mitm/"
    )
)

REM Add CQG protobuf files
for %%f in (%CQG%\common\*.py) do (
    set PYI_EXTRA=!PYI_EXTRA! --add-data "%%f;proxy/cqg/common/"
)
for %%f in (%CQG%\WebAPI\*.py) do (
    set PYI_EXTRA=!PYI_EXTRA! --add-data "%%f;proxy/cqg/WebAPI/"
)

python -m PyInstaller --onedir --name DeepChartsProxy ^
    --distpath "%DIST%" ^
    --paths "%MITM%" ^
    --paths "%CQG%" ^
    --paths "%CQG%\common" ^
    --paths "%CQG%\WebAPI" ^
    --clean --noconfirm ^
    !PYI_EXTRA! ^
    "%ENTRY%"

if exist "%DIST%\DeepChartsProxy\DeepChartsProxy.exe" (
    echo.
    echo [+] Build SUCCESS
    dir "%DIST%\DeepChartsProxy\DeepChartsProxy.exe"
) else (
    echo [!] Build FAILED
    exit /b 1
)
