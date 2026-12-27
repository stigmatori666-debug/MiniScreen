# Собирает приёмник кадров для экрана (нужен Zig: https://ziglang.org/download/).
param([string]$Zig = 'D:\Claude\zig\zig-x86_64-windows-0.17.1\zig.exe')
& $Zig cc -target arm-linux-musleabihf -mcpu=cortex_a7 -O3 -Wall -Wextra -static -s -o "$PSScriptRoot\cast" "$PSScriptRoot\cast.c"
exit $LASTEXITCODE
