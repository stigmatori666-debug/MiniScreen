# Анимация при включении мини-экрана. Убрать её: удалить папку /data/minipc.
dir=/data/minipc
[ -x $dir/player ] && [ -f $dir/boot.bin ] || exit 0
# Штатная программа стартует следом: дожидаемся её и ставим на паузу, чтобы не рисовала поверх.
i=0
while [ -z "$(pidof PCMonitorLinux)" ] && [ $i -lt 100 ]; do usleep 100000 2>/dev/null || sleep 1; i=$((i+1)); done
p=$(pidof PCMonitorLinux)
[ -n "$p" ] && kill -STOP $p
$dir/player play $dir/boot.bin
[ -n "$p" ] && kill -CONT $p
