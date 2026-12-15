#!/bin/sh
# Runs a command while holding the machine-wide render lock, so render suites started from different checkouts and
# worktrees queue instead of sharing one GPU (and the CPU lavapipe needs). The justfile wraps `test-render`,
# `test-render-filter`, `golden-update` and `render-tests-linux` in it; CI calls dotnet directly and takes no lock.
#
#   build/render-lock.sh <command> [args...]
#
# The lock is flock(2) on $XDG_CACHE_HOME/mainframe/render.lock (default ~/.cache/mainframe): it belongs to the open
# file, so it is released however the holder ends (Ctrl-C, kill, crash) and never goes stale. A second run prints who
# holds it (render.lock.owner) and waits. Perl because macOS ships no flock(1). See docs/design/testing.md#render-lock.
set -eu
exec perl -e '
use strict;
use warnings;
use Fcntl qw(:flock);
use File::Path qw(make_path);
use POSIX qw(strftime);
use Cwd qw(getcwd);

my $dir = ($ENV{XDG_CACHE_HOME} || "$ENV{HOME}/.cache") . "/mainframe";
make_path($dir);
open(my $lock, ">>", "$dir/render.lock") or die "render lock: cannot open $dir/render.lock: $!\n";
unless (flock($lock, LOCK_EX | LOCK_NB)) {
    my $owner = "another run";
    if (open(my $f, "<", "$dir/render.lock.owner")) { chomp($owner = <$f> // $owner); close $f; }
    print STDERR "waiting for render lock held by $owner (Ctrl-C gives up)\n";
    flock($lock, LOCK_EX) or die "render lock: $!\n";
}

my $where = getcwd() // ".";
open(my $o, ">", "$dir/render.lock.owner") or die "render lock: cannot write the owner note: $!\n";
print $o "$where (pid $$, @ARGV[0..($#ARGV < 3 ? $#ARGV : 3)], since " . strftime("%H:%M:%S", localtime) . ")\n";
close $o;

my $status = system(@ARGV); # the lock stays held: $lock is open until this process exits
exit($status == -1 ? 127 : $status & 127 ? 128 + ($status & 127) : $status >> 8);
' -- "$@"
