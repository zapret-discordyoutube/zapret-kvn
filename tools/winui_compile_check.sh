#!/bin/bash
# Compiles every C# file of the WinUI program on Linux in half a minute, before a turn on win10 is spent (2026-12-22). The XAML compiler runs only
# on Windows, so what it writes (InitializeComponent and the named fields) is replaced by stubs made from the .xaml files. Finds a missing file in
# Spike.csproj, a wrong name, a wrong type; does NOT check the XAML itself, {x:Bind} or how a page looks.
# Usage: tools/winui_compile_check.sh   (DOTNET=path of the SDK's dotnet, default «dotnet»)
set -euo pipefail
TREE=$(cd "$(dirname "$0")/.." && pwd); OUT=$(mktemp -d /dev/shm/winui-check.XXXXXX); trap 'rm -rf "$OUT"' EXIT
rsync -a --exclude bin --exclude obj --exclude .git --exclude docs "$TREE/" "$OUT/tree/"
python3 -I - "$OUT" <<'PY'
import glob, re, sys, xml.etree.ElementTree as E
out = sys.argv[1]; app = out + '/tree/app/winui/'; x = '{http://schemas.microsoft.com/winfx/2006/xaml}'
spaces = ['Controls', 'Controls.Primitives', 'Shapes', 'Media', 'Media.Animation', 'Documents', 'Media.Imaging']
using = ' '.join(['using Microsoft.UI.Xaml;'] + ['using Microsoft.UI.Xaml.%s;' % s for s in spaces]); lines = ['#pragma warning disable']
for path in glob.glob(app + 'Gen/**/*.xaml', recursive=True) + [app + 'MainWindow.xaml', app + 'App.xaml'] + glob.glob(out + '/tree/app/ui-shared/**/*.xaml', recursive=True):
    root = E.parse(path).getroot(); full = root.get(x + 'Class')
    if not full: continue
    space, _, name = full.rpartition('.'); fields = {}
    for e in root.iter():
        field = e.get(x + 'Name')
        if field: uri, _, tag = e.tag[1:].partition('}'); fields.setdefault(field, 'global::%s.%s' % (uri[6:], tag) if uri.startswith('using:') else tag)
    lines.append('namespace %s { %s partial class %s { void InitializeComponent() { } %s } }' % (space, using, name, ' '.join('internal %s %s = null!;' % (t, f) for f, t in fields.items())))
open(out + '/stubs.cs', 'w').write('\n'.join(lines)); project = open(app + 'Spike.csproj').read()
files = ';'.join(app + f.replace('\\', '/') for f in re.search(r'<Compile Include="([^"]+)"', project)[1].split(';'))
packages = ''.join('<PackageReference Include="%s" Version="%s" ExcludeAssets="build;buildTransitive;contentFiles" />' % p for p in re.findall(r'<PackageReference Include="([^"]+)" Version="([^"]+)"', project) if not re.search('BuildTools|Runtime', p[0]))
open(out + '/check.csproj', 'w').write('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0-windows10.0.19041.0</TargetFramework><RootNamespace>Spike</RootNamespace><EnableWindowsTargeting>true</EnableWindowsTargeting><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings><AllowUnsafeBlocks>true</AllowUnsafeBlocks><EnableDefaultCompileItems>false</EnableDefaultCompileItems><DefineConstants>$(DefineConstants);WINUI</DefineConstants></PropertyGroup><ItemGroup><Compile Include="stubs.cs;%s" />%s<ProjectReference Include="tree/app/core/Kvn.Core.csproj" /><ProjectReference Include="tree/app/tray/Kvn.Tray.csproj" /></ItemGroup></Project>' % (files, packages))
PY
cd "$OUT"; if "${DOTNET:-dotnet}" build -nologo -v:q check.csproj > build.log 2>&1; then echo "WinUI code compiles"; else grep -E "error" build.log | sort -u | cut -c1-300 | head -30; exit 1; fi
