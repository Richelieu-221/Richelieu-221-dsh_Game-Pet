// Clicks the pet and fires the hotkey by posting window messages, so the
// interaction path can be tested without touching the real mouse or keyboard.
//
//   node tools/probe-interaction.mjs click
//   node tools/probe-interaction.mjs hotkey
//   node tools/probe-interaction.mjs list
//
// It only posts messages to GamePet's own windows; nothing else on the desktop
// is affected.

import { execFile } from 'node:child_process';
import { promisify } from 'node:util';

const run = promisify(execFile);

const SCAN = `
using System;
using System.Text;
using System.Runtime.InteropServices;
class Scan {
  public delegate bool Proc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(Proc cb, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
  public static void Main(string[] args) {
    int pid = int.Parse(args[0]);
    EnumWindows(delegate(IntPtr h, IntPtr l) {
      uint owner; GetWindowThreadProcessId(h, out owner);
      if ((int)owner != pid) return true;
      var t = new StringBuilder(256); GetWindowTextW(h, t, 256);
      int ex = GetWindowLong(h, -20);
      Console.WriteLine(h.ToInt64() + "|" + ex.ToString("X8") + "|" + t.ToString());
      return true;
    }, IntPtr.Zero);
  }
}
`;

const POST = `
using System;
using System.Runtime.InteropServices;
class Post {
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
  public static void Main(string[] args) {
    IntPtr h = new IntPtr(long.Parse(args[0]));
    uint msg = uint.Parse(args[1]);
    IntPtr w = new IntPtr(long.Parse(args[2]));
    IntPtr l = new IntPtr(long.Parse(args[3]));
    Console.WriteLine(PostMessage(h, msg, w, l) ? "posted" : "post failed");
  }
}
`;

async function compile(source, name) {
  const { writeFile } = await import('node:fs/promises');
  const { tmpdir } = await import('node:os');
  const { join } = await import('node:path');
  const cs = join(tmpdir(), name + '.cs');
  const exe = join(tmpdir(), name + '.exe');
  await writeFile(cs, source, 'utf8');
  await run('C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe', [
    '/nologo',
    '/utf8output',
    '/target:exe',
    '/platform:x64',
    '/out:' + exe,
    cs,
  ]);
  return exe;
}

async function gamePetPid() {
  const { stdout } = await run('powershell.exe', [
    '-NoProfile',
    '-Command',
    "(Get-Process -Name GamePet -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Id)",
  ]);
  const pid = Number(stdout.trim());
  if (!Number.isFinite(pid) || pid === 0) throw new Error('GamePet is not running');
  return pid;
}

async function main() {
  const command = process.argv[2] || 'list';
  const pid = await gamePetPid();
  const scanner = await compile(SCAN, 'gp-scan');
  const { stdout } = await run(scanner, [String(pid)]);
  const windows = stdout
    .split(/\r?\n/)
    .filter((line) => line.includes('|'))
    .map((line) => {
      const [handle, ex, title] = line.split('|');
      return { handle: Number(handle), ex, title };
    });

  const pet = windows.find((w) => w.ex === '08090088');
  const hotkey = windows.find((w) => w.title === 'GamePetHotkey');
  const panel = windows.find((w) => w.title === 'Game Pet');

  if (command === 'list') {
    for (const w of windows) console.log(w.handle, w.ex, JSON.stringify(w.title));
    return;
  }

  const poster = await compile(POST, 'gp-post');
  if (command === 'click') {
    if (!pet) throw new Error('pet window not found');
    console.log('pet window:', pet.handle);
    await run(poster, [String(pet.handle), String(0x0201), '1', '100']); // WM_LBUTTONDOWN
    await new Promise((r) => setTimeout(r, 120));
    await run(poster, [String(pet.handle), String(0x0202), '0', '100']); // WM_LBUTTONUP
    console.log('clicked');
    return;
  }

  if (command === 'hotkey') {
    if (!hotkey) throw new Error('hotkey window not found');
    console.log('hotkey window:', hotkey.handle, 'panel before:', panel ? panel.handle : 'none');
    await run(poster, [String(hotkey.handle), String(0x0312), String(0x4741), '0']); // WM_HOTKEY
    console.log('hotkey posted');
    return;
  }

  throw new Error('unknown command: ' + command);
}

main().catch((error) => {
  console.error('failed:', error.message);
  process.exit(1);
});
