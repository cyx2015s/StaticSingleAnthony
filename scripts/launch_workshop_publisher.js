// Windows Script Host JScript entry point for Task Scheduler.
if (WScript.Arguments.length !== 3) {
    WScript.Quit(2);
}

var pwsh = WScript.Arguments.Item(0);
var worker = WScript.Arguments.Item(1);
var config = WScript.Arguments.Item(2);
var command = '"' + pwsh + '" -NoLogo -NoProfile -NonInteractive -File "' +
    worker + '" -ConfigPath "' + config + '"';

// Run hidden from process start, and keep the task alive until the worker exits.
var shell = new ActiveXObject("WScript.Shell");
WScript.Quit(shell.Run(command, 0, true));
