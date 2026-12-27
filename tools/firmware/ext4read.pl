# Read-only ext4 reader for the card image.
# usage: perl ext4read.pl image partition_offset ls|cat [path]
use strict; use warnings;
my ($img, $base, $cmd, $arg) = @ARGV;
open my $fh, '<:raw', $img or die "open: $!";
sub rd { my ($off, $len) = @_; seek $fh, $base + $off, 0 or die; my $b = ''; read($fh, $b, $len) == $len or die "short read"; $b }
my $sb = rd(1024, 1024);
die "not ext4" unless unpack('v', substr($sb, 56, 2)) == 0xEF53;
my $bs = 1024 << unpack('V', substr($sb, 24, 4));
my $first = unpack('V', substr($sb, 20, 4));
my $ipg = unpack('V', substr($sb, 40, 4));
my $isize = unpack('v', substr($sb, 88, 2)) || 128;
my $dsize = (unpack('V', substr($sb, 96, 4)) & 0x80) ? unpack('v', substr($sb, 254, 2)) : 32;
sub inode {
    my $n = shift;
    my $g = int(($n - 1) / $ipg); my $i = ($n - 1) % $ipg;
    my $d = rd(($first + 1) * $bs + $g * $dsize, $dsize);
    my $table = unpack('V', substr($d, 8, 4));
    $table += unpack('V', substr($d, 40, 4)) * 4294967296 if $dsize > 32;
    my $raw = rd($table * $bs + $i * $isize, 128);
    return { mode => unpack('v', substr($raw, 0, 2)), size => unpack('V', substr($raw, 4, 4)) + unpack('V', substr($raw, 108, 4)) * 4294967296,
             flags => unpack('V', substr($raw, 32, 4)), block => substr($raw, 40, 60) };
}
sub extents {
    my ($node, $map) = @_;
    my ($magic, $entries, undef, $depth) = unpack('v4', substr($node, 0, 8));
    die "bad extent" unless $magic == 0xF30A;
    for my $k (0 .. $entries - 1) {
        my $e = substr($node, 12 + 12 * $k, 12);
        if ($depth) { my (undef, $lo, $hi) = unpack('V V v', $e); extents(rd(($hi * 4294967296 + $lo) * $bs, $bs), $map) }
        else { my ($log, $len, $hi, $lo) = unpack('V v v V', $e); my $un = $len > 32768; $len -= 32768 if $un;
               unless ($un) { $map->{$log + $_} = $hi * 4294967296 + $lo + $_ for 0 .. $len - 1 } }
    }
}
sub indirect {
    my ($blk, $level, $list, $want) = @_;
    return if @$list >= $want;
    my @p = $blk ? unpack('V*', rd($blk * $bs, $bs)) : (0) x ($bs / 4);
    for (@p) { last if @$list >= $want; if ($level) { indirect($_, $level - 1, $list, $want) } else { push @$list, $_ } }
}
sub data {
    my $in = shift;
    my %map; my $want = int(($in->{size} + $bs - 1) / $bs);
    if ($in->{flags} & 0x80000) { extents($in->{block}, \%map) }
    else {
        my @b = unpack('V15', $in->{block}); my @l = @b[0 .. 11];
        indirect($b[12], 0, \@l, $want); indirect($b[13], 1, \@l, $want); indirect($b[14], 2, \@l, $want);
        $map{$_} = $l[$_] for grep { $l[$_] } 0 .. $#l;
    }
    my $out = '';
    for my $k (0 .. $want - 1) { $out .= defined $map{$k} ? rd($map{$k} * $bs, $bs) : "\0" x $bs }
    return substr($out, 0, $in->{size});
}
sub entries {
    my $d = data(shift); my @r; my $p = 0;
    while ($p + 8 <= length $d) {
        my ($ino, $len, $nl) = unpack('V v C', substr($d, $p, 7));
        last if $len < 8;
        my $name = substr($d, $p + 8, $nl);
        push @r, [$name, $ino] if $ino && $name ne '.' && $name ne '..';
        $p += $len;
    }
    return @r;
}
sub target { my $in = shift; $in->{size} < 60 && !($in->{flags} & 0x80000) ? substr($in->{block}, 0, $in->{size}) : data($in) }
sub walk {
    my ($n, $path, $seen) = @_;
    return if $seen->{$n}++;
    for my $e (sort { $a->[0] cmp $b->[0] } entries(inode($n))) {
        my ($name, $c) = @$e; my $in = inode($c); my $type = $in->{mode} & 0xF000; my $p = "$path/$name";
        if ($type == 0x4000) { print "d $p\n"; walk($c, $p, $seen) }
        elsif ($type == 0xA000) { print "l $p -> ", target($in), "\n" }
        else { print "f $p $in->{size}\n" }
    }
}
sub find {
    my $n = 2;
    for my $part (grep { length } split m{/}, shift) {
        my ($hit) = grep { $_->[0] eq $part } entries(inode($n)) or die "no such path\n";
        die "no such path\n" unless $hit;
        $n = $hit->[1];
    }
    return inode($n);
}
binmode STDOUT;
if ($cmd eq "blocks") { my $in = find($arg); my %m; die "no extents" unless $in->{flags} & 0x80000; extents($in->{block}, \%m); print "size $in->{size} bs $bs\n"; print "$_ ", $base + $m{$_} * $bs, "\n" for sort { $a <=> $b } keys %m; exit }
if ($cmd eq 'ls') { walk(2, '', {}) } else { print data(find($arg)) }
