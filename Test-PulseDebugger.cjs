// Integration test for a disposable Empty World running the SDK Pulse example.
// node Test-PulseDebugger.cjs <netcoredbg.exe> <game PID> <extracted SDK folder>
const { spawn } = require('node:child_process');
const path = require('node:path');
const fs = require('node:fs');
const [, , adapter, processId, kit, option] = process.argv;
// Opt in only on a disposable world. This exercises the historical native crash sequence.
const rapid = option === '--rapid-detach-test';
if (option && !rapid) throw Error('Unknown option');
if (!kit || !/^[1-9]\d*$/.test(processId)) throw Error('Specify debugger, game PID and SDK folder.');
const file = path.resolve(kit, 'Examples/Pulse/Mod.cs');
const log = path.resolve(kit, 'SE2ML.log');
const line = fs.readFileSync(file, 'utf8').split('\n').findIndex(s => s.includes('var activity =')) + 1;
const samples = () => fs.readFileSync(log, 'utf8').split('\n').filter(s =>
    s.includes(' pid=' + processId + ' [Pulse] ') && s.includes(' Sample ['));
if (!line || !samples().at(-1)?.includes('attached=False')) throw Error('Wait for an unattached Pulse sample.');
const child = spawn(path.resolve(adapter), ['--interpreter=vscode'], {
    windowsHide: true, stdio: ['pipe', 'pipe', 'inherit']
});
let seq = 0, buffer = Buffer.alloc(0), stopped, disconnected = false;
const pending = new Map();
function request(command, args = {}) {
    return new Promise((resolve, reject) => {
        const data = JSON.stringify({ seq: ++seq, type: 'request', command, arguments: args });
        pending.set(seq, { resolve, reject });
        child.stdin.write('Content-Length: ' + Buffer.byteLength(data) + '\r\n\r\n' + data);
    });
}
const breakpoint = new Promise(resolve => { stopped = resolve; });
child.stdout.on('data', chunk => {
    buffer = Buffer.concat([buffer, chunk]);
    for (;;) {
        const end = buffer.indexOf('\r\n\r\n');
        if (end < 0) return;
        const size = Number(buffer.toString('ascii', 0, end).match(/Content-Length:\s*(\d+)/i)[1]);
        if (buffer.length < end + 4 + size) return;
        const msg = JSON.parse(buffer.toString('utf8', end + 4, end + 4 + size));
        buffer = buffer.subarray(end + 4 + size);
        if (msg.event === 'stopped') stopped(msg.body);
        const job = pending.get(msg.request_seq);
        if (!job) continue;
        pending.delete(msg.request_seq);
        if (msg.success) job.resolve(msg.body);
        else job.reject(Error(msg.command + ': ' + msg.message));
    }
});
child.on('close', () => {
    if (!disconnected) process.exitCode = 1;
    for (const job of pending.values()) job.reject(Error('Debugger exited'));
});
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
async function main() {
    await request('initialize', { adapterID: 'coreclr', pathFormat: 'path', linesStartAt1: true, columnsStartAt1: true });
    const source = { name: 'Mod.cs', path: file };
    await Promise.all([
        request('attach', { processId: Number(processId), justMyCode: true }),
        request('setBreakpoints', { source, breakpoints: [{ line }] }),
        request('configurationDone')
    ]);
    let top;
    const hit = await Promise.race([breakpoint, wait(15000).then(() => null)]);
    const start = samples().length;
    try {
        if (hit) top = (await request('stackTrace', { threadId: hit.threadId, levels: 1 })).stackFrames[0];
    } finally {
        // Clear the patch first. Normal runs also require three resumed samples.
        await request('setBreakpoints', { source, breakpoints: [] });
        if (hit) await request('continue', { threadId: hit.threadId });
    }
    const deadline = Date.now() + 18000;
    while (!rapid && samples().slice(start).filter(s => s.includes('attached=True')).length < 3) {
        if (Date.now() > deadline) throw Error('Pulse did not resume. Inspect the disposable game session.');
        await wait(200);
    }
    const before = samples().length;
    await request('disconnect', { terminateDebuggee: false });
    disconnected = true;
    child.stdin.end();
    for (let i = 0; i < 60; i++) {
        await wait(200);
        if (!samples().slice(before).some(s => s.includes('attached=False'))) continue;
        if (hit?.reason !== 'breakpoint' || top?.line !== line || !top?.name.includes('Sample'))
            throw Error('Expected Pulse.Sample breakpoint was not reached');
        console.log('Pulse.Sample line', line, rapid ? 'rapid disconnect followed by sample.' : 'resumed before detach and sampled after disconnect.');
        return;
    }
    throw Error('No post-detach sample');
}
main().catch(error => {
    console.error(error);
    process.exitCode = 1;
    child.stdin.end();
});
