/* pty-run: run a command on a fresh Cygwin pty and copy its output to stdout.
 * Answers cursor position queries (ESC [ 6 n) like a terminal would: Cygwin
 * sends one before giving a native program a pseudo console, and skips the
 * pseudo console when no answer comes.
 *
 * Build (MSYS2 / Git for Windows SDK, MSYS shell):  gcc -o pty-run pty-run.c
 * Usage:  pty-run <program> [args...]
 */
#define _GNU_SOURCE /* memmem */
#include <pty.h>
#include <stdio.h>
#include <string.h>
#include <sys/wait.h>
#include <unistd.h>

int main (int argc, char **argv)
{
  if (argc < 2)
    {
      fprintf (stderr, "usage: pty-run <program> [args...]\n");
      return 2;
    }
  int master;
  pid_t pid = forkpty (&master, NULL, NULL, NULL);
  if (pid < 0)
    {
      perror ("forkpty");
      return 1;
    }
  if (pid == 0)
    {
      execvp (argv[1], argv + 1);
      perror ("execvp");
      _exit (127);
    }
  char buf[4096];
  ssize_t n;
  while ((n = read (master, buf, sizeof buf)) > 0)
    {
      if (memmem (buf, n, "\033[6n", 4))
	write (master, "\033[1;1R", 6);
      fwrite (buf, 1, n, stdout);
      fflush (stdout);
    }
  int status;
  waitpid (pid, &status, 0);
  return WIFEXITED (status) ? WEXITSTATUS (status) : 1;
}
