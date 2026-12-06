/* ptybridge: run a command on a Cygwin pty; relay our stdin/stdout (pipes) to the pty master.
 *
 * Spike workaround for S4: inside an MXC container, Cygwin programs whose std handles are a
 * ConPTY console hang, but Cygwin ptys work. The launcher relays the host console over pipes.
 *
 * In-band control from stdin: ESC ] 7 7 7 ; <rows> ; <cols> BEL sets the pty window size
 * (TIOCSWINSZ -> SIGWINCH). Everything else is passed through verbatim.
 * Exit status: the child's exit status.
 *
 * Build (MSYS2, MSYSTEM=MSYS): gcc -O2 -o ptybridge.exe ptybridge.c
 */
#include <errno.h>
#include <pty.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/select.h>
#include <sys/wait.h>
#include <termios.h>
#include <unistd.h>

static int master = -1;
static volatile sig_atomic_t child_done = 0;
static int last_status = 0; /* exit code when the child was reaped inside the loop */

/* Cygwin's select() on the pty master doesn't wake when the slave side closes while stdin is
 * still open, so the bridge also watches for the child's exit. */
static void on_sigchld(int sig)
{
  (void) sig;
  child_done = 1;
}

static void set_size(int rows, int cols)
{
  struct winsize ws = { (unsigned short) rows, (unsigned short) cols, 0, 0 };
  ioctl(master, TIOCSWINSZ, &ws);
}

static int write_all(int fd, const char *buf, size_t n)
{
  while (n > 0)
    {
      ssize_t w = write(fd, buf, n);
      if (w < 0)
        {
          if (errno == EINTR)
            continue;
          return -1;
        }
      buf += w;
      n -= (size_t) w;
    }
  return 0;
}

/* Copy stdin bytes to the master, removing ESC ] 777 ; r ; c BEL sequences and applying them. */
static char ctl[64];
static size_t ctl_len = 0;

static void feed_input(const char *buf, size_t n)
{
  static const char prefix[] = "\x1b]777;";
  char out[8192];
  size_t o = 0;
  for (size_t i = 0; i < n; i++)
    {
      char ch = buf[i];
      if (ctl_len > 0 || ch == '\x1b')
        {
          if (ctl_len < sizeof ctl - 1)
            ctl[ctl_len++] = ch;
          ctl[ctl_len] = 0;
          size_t plen = sizeof prefix - 1;
          size_t cmp = ctl_len < plen ? ctl_len : plen;
          if (memcmp(ctl, prefix, cmp) != 0)
            { /* not ours: flush what we held */
              memcpy(out + o, ctl, ctl_len);
              o += ctl_len;
              ctl_len = 0;
            }
          else if (ctl_len > plen && ch == '\x07')
            {
              int rows = 0, cols = 0;
              if (sscanf(ctl + plen, "%d;%d", &rows, &cols) == 2 && rows > 0 && cols > 0)
                set_size(rows, cols);
              ctl_len = 0;
            }
          else if (ctl_len == sizeof ctl - 1)
            {
              memcpy(out + o, ctl, ctl_len);
              o += ctl_len;
              ctl_len = 0;
            }
        }
      else
        out[o++] = ch;
      if (o > sizeof out - sizeof ctl)
        {
          write_all(master, out, o);
          o = 0;
        }
    }
  if (o)
    write_all(master, out, o);
}

int main(int argc, char **argv)
{
  if (argc < 2)
    {
      fprintf(stderr, "usage: ptybridge <program> [args...]\n");
      return 2;
    }
  struct winsize ws = { 24, 80, 0, 0 };
  pid_t pid = forkpty(&master, NULL, NULL, &ws);
  if (pid < 0)
    {
      perror("ptybridge: forkpty");
      return 125;
    }
  if (pid == 0)
    {
      execvp(argv[1], argv + 1);
      perror("ptybridge: exec");
      _exit(127);
    }
  signal(SIGPIPE, SIG_IGN);
  struct sigaction sa;
  memset(&sa, 0, sizeof sa);
  sa.sa_handler = on_sigchld;
  sigaction(SIGCHLD, &sa, NULL);
  int in_open = 1;
  char buf[8192];
  for (;;)
    {
      if (child_done)
        { /* drain what the child left in the pty, then stop */
          for (;;)
            { /* output may still be in transit through the pty: wait up to 300 ms for more */
              struct timeval grace = { 0, 300000 };
              fd_set rd;
              FD_ZERO(&rd);
              FD_SET(master, &rd);
              if (select(master + 1, &rd, NULL, NULL, &grace) <= 0)
                break;
              ssize_t n = read(master, buf, sizeof buf);
              if (n <= 0 || write_all(STDOUT_FILENO, buf, (size_t) n) < 0)
                break;
            }
          break;
        }
      fd_set rd;
      FD_ZERO(&rd);
      FD_SET(master, &rd);
      if (in_open)
        FD_SET(STDIN_FILENO, &rd);
      int maxfd = master > STDIN_FILENO ? master : STDIN_FILENO;
      struct timeval tick = { 0, 200000 }; /* re-check child_done even if no signal arrives */
      int rc = select(maxfd + 1, &rd, NULL, NULL, &tick);
      if (rc < 0)
        {
          if (errno == EINTR)
            continue;
          break;
        }
      if (rc == 0)
        {
          int st = 0;
          if (waitpid(pid, &st, WNOHANG) == pid)
            {
              last_status = WIFEXITED(st) ? WEXITSTATUS(st) : 128 + WTERMSIG(st);
              child_done = 2; /* reaped here; skip the final waitpid */
              continue;
            }
          continue;
        }
      if (FD_ISSET(master, &rd))
        {
          ssize_t n = read(master, buf, sizeof buf);
          if (n <= 0)
            break; /* child closed the pty */
          if (write_all(STDOUT_FILENO, buf, (size_t) n) < 0)
            break;
        }
      if (in_open && FD_ISSET(STDIN_FILENO, &rd))
        {
          ssize_t n = read(STDIN_FILENO, buf, sizeof buf);
          if (n <= 0)
            in_open = 0;
          else
            feed_input(buf, (size_t) n);
        }
    }
  int status = 0;
  if (child_done == 2)
    return last_status;
  waitpid(pid, &status, 0);
  return WIFEXITED(status) ? WEXITSTATUS(status) : 128 + WTERMSIG(status);
}
