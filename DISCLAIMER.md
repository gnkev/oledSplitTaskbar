# Disclaimer

**OledSplitTaskbar** (the "Software") is experimental **beta** software. Read this disclaimer
before downloading, building, installing or running it. By doing any of those things, you
acknowledge that you have read it and agree to use the Software entirely at your own risk.
If you do not agree, do not use the Software.

This disclaimer adds to the [MIT License](LICENSE) under which the Software is distributed.
It does not restrict any right the License grants.

## 1. No warranty

The Software is provided **"AS IS" and "AS AVAILABLE", without warranty of any kind**, express,
implied or statutory. This includes, without limitation, any warranty of merchantability, fitness
for a particular purpose, title, non-infringement, accuracy, reliability or compatibility. There is
also no warranty that the Software will be error-free, uninterrupted, secure, or that it will work
with your hardware, drivers or version of Windows.

## 2. No guarantee against display damage

The Software is intended to *reduce* the time a static taskbar is shown on selected monitors. It
does **not** guarantee that it will prevent or reduce burn-in, image retention or any other display
damage. OLED and other displays can still be damaged by other static content, brightness settings,
usage patterns or manufacturing factors. Follow your display manufacturer's guidance. The Software
is not a substitute for it.

## 3. What the Software changes, and your responsibility

While running, the Software changes system-wide Windows settings and the state of windows that
belong to other programs:

- the global taskbar auto-hide setting;
- the window style and transparency of taskbar windows;
- the desktop work area of monitors;
- the size and position of maximized windows of other applications.

It tries to restore these on exit and after an unclean exit, but this can fail, for example after
a crash, power loss, a Windows update or a change in Explorer's behaviour. The
[README](README.md#if-something-is-left-behind) describes how to recover manually. You are solely
responsible for:

- deciding whether the Software is suitable for your system;
- backing up your data and settings;
- any consequences of running it, including running it on systems you do not own or administer
  (check your employer's or organisation's policies first).

## 4. Limitation of liability

**To the maximum extent permitted by applicable law**, in no event shall the author, copyright holders
or contributors be liable for any claim, damages or other liability. That includes any direct,
indirect, incidental, special, exemplary, punitive or consequential damages, and, without limitation:

- loss of data or work;
- system instability or misconfiguration;
- display damage including burn-in;
- loss of profits, revenue or business opportunity;
- business interruption;
- cost of substitute goods or services.

This applies however caused and under any theory of liability, whether in contract, strict liability
or tort (including negligence or otherwise). It applies even if advised of the possibility of such damages.

Some jurisdictions do not allow certain warranties to be excluded or certain liability to be limited.
In those jurisdictions, the exclusions and limitations above apply to the greatest extent permitted
by law.

## 5. No support or maintenance obligation

The author has no obligation to provide support, maintenance, updates, bug fixes or security fixes.
The Software may change, or development may stop, at any time without notice.

## 6. Unofficial software and trademarks

The Software is an independent project. It is **not affiliated with, endorsed by, or sponsored by**
Microsoft Corporation, Advanced Micro Devices (AMD), or any display or hardware manufacturer. It uses
undocumented Windows behaviour that Microsoft may change at any time.

Microsoft and Windows are trademarks of the Microsoft group of companies. All other product names and
trademarks belong to their respective owners and are used only to describe compatibility.

## 7. Unsigned binaries

Release binaries are not code-signed. Windows SmartScreen or antivirus software may warn about them.
Only download releases from this repository, verify the published SHA-256 checksum, or build from source.
