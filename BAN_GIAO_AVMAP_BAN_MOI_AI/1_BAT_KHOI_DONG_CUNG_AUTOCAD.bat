@echo off
setlocal EnableDelayedExpansion
title AVMap - Bat Tu Dong Khoi Dong Cung AutoCAD

echo ========================================================
echo     BAT TU DONG KHOI DONG AVMAP CUNG AUTOCAD (.BUNDLE)
echo ========================================================
echo.

set "BUNDLE_DIR=%APPDATA%\Autodesk\ApplicationPlugins\AVMap.bundle"
set "CONTENTS_DIR=%BUNDLE_DIR%\Contents"
set "SRC_DIR=%~dp0"
set "DATA_DIR="

if exist "%SRC_DIR%AVMap_AutoCAD.dll" (
    set "DATA_DIR=%SRC_DIR%"
) else if exist "%SRC_DIR%AutoCAD\AVMap_AutoCAD.dll" (
    set "DATA_DIR=%SRC_DIR%AutoCAD\"
) else if exist "%SRC_DIR%..\AutoCAD\AVMap_AutoCAD.dll" (
    set "DATA_DIR=%SRC_DIR%..\AutoCAD\"
)

echo [*] Dang tao thu muc .bundle Autodesk...
if not exist "%CONTENTS_DIR%" mkdir "%CONTENTS_DIR%"

echo [*] Dang sao chep cac file AVMap vao thu muc .bundle...
if defined DATA_DIR (
    del /q /f "%CONTENTS_DIR%\*.*" >nul 2>&1
    copy /y "%DATA_DIR%*.dll" "%CONTENTS_DIR%\" >nul
    copy /y "%DATA_DIR%*.json" "%CONTENTS_DIR%\" >nul
    if exist "%DATA_DIR%version.json" copy /y "%DATA_DIR%version.json" "%CONTENTS_DIR%\version.json" >nul
    if exist "%DATA_DIR%AVMapUpdater.exe" (
        copy /y "%DATA_DIR%AVMapUpdater.exe" "%CONTENTS_DIR%\AVMapUpdater.exe" >nul
    ) else if exist "%SRC_DIR%BAN_GIAO_AVMAP_BAN_MOI_AI\AutoCAD\AVMapUpdater.exe" (
        copy /y "%SRC_DIR%BAN_GIAO_AVMAP_BAN_MOI_AI\AutoCAD\AVMapUpdater.exe" "%CONTENTS_DIR%\AVMapUpdater.exe" >nul
    ) else if exist "%SRC_DIR%Updater\bin\Release\net48\AVMapUpdater.exe" (
        copy /y "%SRC_DIR%Updater\bin\Release\net48\AVMapUpdater.exe" "%CONTENTS_DIR%\AVMapUpdater.exe" >nul
    )
    if exist "%DATA_DIR%runtimes" xcopy /e /i /y "%DATA_DIR%runtimes" "%CONTENTS_DIR%\runtimes" >nul 2>&1
) else (
    echo [CANH BAO] Khong tim thay file AVMap_AutoCAD.dll!
)

echo [*] Dang tao file cau hinh PackageContents.xml...
(
echo ^<?xml version="1.0" encoding="utf-8"?^>
echo ^<ApplicationPackage SchemaVersion="1.0" AppVersion="2.1.4" Author="AVMap Team" ProductCode="{0F72D04A-D8A8-4F11-8BD4-73891461A639}" Name="AVMap" Description="AVMap - Ban Do Nen &amp; GIS AutoCAD"^>
echo   ^<CompanyDetails Name="AVMap" Url="https://github.com/tienhoaa/AVMap" /^>
echo   ^<Components Description="CAD Components"^>
echo     ^<RuntimeRequirements OS="Win64" Platform="AutoCAD*" SeriesMin="R19.0" /^>
echo     ^<ComponentEntry AppName="AVMap" ModuleName="./Contents/AVMap_AutoCAD.dll" AppType=".NET" LoadOnAutoCADStartup="True" /^>
echo   ^</Components^>
echo ^</ApplicationPackage^>
) > "%BUNDLE_DIR%\PackageContents.xml"

echo.
echo ========================================================
echo  [THANH CONG] DA BAT TU DONG KHOI DONG CUNG AUTOCAD!
echo ========================================================
echo.
echo  Tu lan mo AutoCAD tiep theo, AVMap se tu dong nạp 100%%
echo  ma ban KHONG CAN go lenh NETLOAD nua!
echo.
echo  Ban co the dong CAD va mo lai de kiem tra.
echo.
pause
