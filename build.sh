#!/bin/sh
# LIB = Ordner mit Microsoft.Web.WebView2.*.dll (net462) und runtimes/win-x64/native/WebView2Loader.dll
mkdir -p build
mcs -langversion:7.2 -target:winexe -platform:x64 -optimize+ -out:build/WandKiosk.exe src/*.cs \
 -r:System.Windows.Forms -r:System.Drawing -r:System.Management -r:System.Web.Extensions -r:$LIB/Microsoft.Web.WebView2.Core.dll -r:$LIB/Microsoft.Web.WebView2.WinForms.dll \
 -resource:src/bridge.js,bridge.js -resource:src/article.js,article.js -resource:src/dock.js,dock.js -resource:src/cam.html,cam.html -resource:src/face.js,face.js -resource:$LIB/Microsoft.Web.WebView2.Core.dll,Microsoft.Web.WebView2.Core.dll \
 -resource:$LIB/Microsoft.Web.WebView2.WinForms.dll,Microsoft.Web.WebView2.WinForms.dll -resource:$LIB/runtimes/win-x64/native/WebView2Loader.dll,WebView2Loader.dll
