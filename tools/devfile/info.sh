id; uname -a; uptime
free
df -h /data /tmp
cat /proc/device-tree/model 2>/dev/null; echo
cat /sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_max_freq /sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq
nproc
cat /sys/class/graphics/fb0/virtual_size /sys/class/graphics/fb0/bits_per_pixel
ls -l /dev/fb0 /dev/cedar_dev /dev/disp /dev/g2d /dev/ttyGS* /dev/ion 2>&1
ls -l /data /tmp
cat /sys/class/udc/*/current_speed
ps w | grep -v '\]$'
dmesg | grep -iE 'gadget|udc|acm|ep[0-9]' | tail -15
