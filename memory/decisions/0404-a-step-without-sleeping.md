# ADR 0404 — A Jolt step without sleeping between its jobs

- **Date:** 2026-12-24
- **Status:** accepted
- **Milestone:** Jolt J5 (issue #397), the speed goal it missed
- **Docs:** docs/physics/physics.md#threading, docs/export/natives.md

## Context

A step of 1,000 awake boxes took 287 µs on the M5 with three workers; the goal is 280 µs. The caller alone took about as long, so the workers gave nothing. Two causes:

- **The caller slept between jobs.** A step is a chain of short jobs, some for one thread and some for all. Jolt's `JobSystemWithBarrier` puts the
  caller to sleep on a semaphore whenever none of its jobs can start, and the workers slept after a very short spin. Waking a thread takes as long as most of those jobs.
- **The solver shares islands out one by one**, from a counter that every thread writes to. A box on a floor is an island of its own, solved faster than
  the counter gets from one core to another. In the cloud the velocities of 1,000 boxes took 243 µs on one thread and 213 µs on four.

## Decision

- **The shim has its own barrier**, a count of jobs that are not done. The caller takes jobs from the queue like a worker while it waits.
- **A thread looks for a job for 50 µs before it sleeps.** Spinning ends with the step: nothing spins between steps.
- **The caller and the workers sleep on separate semaphores.** With one, a worker that woke for nothing and lay down again could take the signal that all
  jobs are done, and the caller never woke.
- **Islands are taken in batches** of up to 16 contacts and constraints (`shim/island_batch.h`). Jolt sorts islands by size, largest first, so the first
  of a batch tells how many fit. Large islands are still taken one by one.
- **The batches need a change in Jolt itself.** The submodule stays as it is upstream: CMake writes a changed copy of `PhysicsSystem.cpp` into the build
  folder, and stops when the lines it replaces are not there exactly as often as expected. A fork of Jolt would have to be kept up to date by hand.

## Consequences

Apple M5, before and after, 0 B allocated in all:

| Step | Before | After |
|---|---|---|
| 1,000 boxes, bodies as nodes | 287 µs | 215 µs |
| 1,000 boxes, bodies of entities | 287 µs | 223 µs |
| 1,000 boxes, `JoltWorld` alone, 3 workers | 243 µs | 181 µs |
| City of 100,000 static and 5,000 awake bodies, 3 workers | 1,288 µs | 983 µs |
| The same, 9 workers | 1,426 µs | 1,044 µs |

- Results are the same as before, bit for bit, on any number of threads: which thread solves an island does not matter to it.
- During a step the threads that it uses are busy for up to 50 µs longer than they have work. More workers than one per 300 bodies still cost more than they give.
- An update of Jolt has to look at `PhysicsSystem.cpp` when the build stops there.
- Tried and left out: finding contacts in larger batches of body pairs (5 % in the cloud), and batches of 8 (4 to 10 % slower than 16) and 32
  (1 to 4 % faster up to 6 workers, slower above).
