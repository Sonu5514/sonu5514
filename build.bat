@echo off
echo .NET 8 SDK chahiye: https://dotnet.microsoft.com/download/dotnet/8.0
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o out
if errorlevel 1 (echo BUILD FAILED & pause & exit /b 1)
echo.
echo Done! exe yahan hai: out\SamsungInfoReader.exe
echo Apne adb.exe (platform-tools) ko bhi out\ folder mein copy kar do.
pause
