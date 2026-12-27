# Runs next to the normal screen program. The PC uploads /data/minipc.cmd (last
# line "#MINIPC-READY"); the output goes back over the same serial port.
cmd=${1:-/data/minipc.cmd}
tty=${2:-/dev/ttyGS0}
tmp=${3:-/tmp}
rm -f $cmd
[ -f /data/minipc/boot.sh ] && sh /data/minipc/boot.sh > $tmp/boot.log 2>&1
while :; do
  sleep 1
  [ -f $cmd ] || continue
  [ "$(tail -n 1 $cmd)" = "#MINIPC-READY" ] || continue
  sleep 2
  mv $cmd $tmp/minipc.run
  sh $tmp/minipc.run > $tmp/minipc.out 2>&1 < /dev/null
  { echo; echo "MINIPC-BEGIN"; cat $tmp/minipc.out; echo; echo "MINIPC-END"; } > $tty
done
