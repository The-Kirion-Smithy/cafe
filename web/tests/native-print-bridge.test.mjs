import test from 'node:test';
import assert from 'node:assert/strict';
import {
  DEFAULT_TIMEOUT_MS,
  getNativePrintBridgeAvailability,
  invokeNativePrintBridge,
  getNativePrinterStatus,
  discoverNativePrinters,
  configureNativePrinter,
  runNativeTestPrint,
  dispatchNativePrintJob,
} from '../src/native-print-bridge.ts';

const BRANCH_ID = '11111111-1111-4111-8111-111111111111';
const TERMINAL_ID = 'pos-counter-1';
const JOB_ID = '22222222-2222-4222-8222-222222222222';
const ESC_POS_B64 = 'G0AA';

function createAndroidMock(handler) {
  const sent = [];
  const win = {
    __cafeAndroidPrintHost: {
      postMessage(raw) {
        const req = JSON.parse(raw);
        sent.push(req);
        if (handler) {
          handler(req, win);
        }
      },
    },
  };
  return { win, sent };
}

function createAndroidWebMessageMock(handler) {
  const sent = [];
  const listeners = new Set();
  function emit(data) {
    for (const fn of [...listeners]) {
      fn({ data });
    }
  }
  const win = {
    __cafeAndroidPrintHost: {
      postMessage(raw) {
        const req = JSON.parse(raw);
        sent.push(req);
        if (handler) {
          handler(req, emit, win);
        }
      },
      addEventListener(type, fn) {
        if (type === 'message') listeners.add(fn);
      },
      removeEventListener(type, fn) {
        if (type === 'message') listeners.delete(fn);
      },
    },
  };
  return { win, sent, emit, listeners };
}

function createWebView2Mock(handler) {
  const sent = [];
  const listeners = new Set();
  const webview = {
    postMessage(raw) {
      const req = JSON.parse(raw);
      sent.push(req);
      if (handler) {
        handler(req, emit, win);
      }
    },
    addEventListener(type, fn) {
      if (type === 'message') listeners.add(fn);
    },
    removeEventListener(type, fn) {
      if (type === 'message') listeners.delete(fn);
    },
  };
  function emit(data) {
    for (const fn of [...listeners]) {
      fn({ data });
    }
  }
  const win = {
    __cafeNativePrintHost: 'windows-webview2',
    chrome: { webview },
  };
  return { win, sent, emit, listeners };
}

test('plain browser fallback reports unavailable and never simulates print success', async () => {
  assert.deepEqual(getNativePrintBridgeAvailability(undefined), {
    available: false,
    platform: 'browser',
    transportKind: 'None',
    reason: 'Native thermal printer bridge is only available inside the Cafe ERP Android or Windows application.',
  });

  assert.deepEqual(getNativePrintBridgeAvailability({}), {
    available: false,
    platform: 'browser',
    transportKind: 'None',
    reason: 'Native thermal printer bridge is only available inside the Cafe ERP Android or Windows application.',
  });

  // Partial Windows object without __cafeNativePrintHost marker must not be trusted
  assert.equal(
    getNativePrintBridgeAvailability({
      chrome: { webview: { postMessage() {}, addEventListener() {} } },
    }).available,
    false,
  );

  const printRes = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: JOB_ID,
      printerAddress: '00:11:22:33:44:55',
      escPosBase64: ESC_POS_B64,
    },
    { win: {} },
  );

  assert.equal(printRes.ok, false);
  assert.equal(printRes.code, 'BRIDGE_UNAVAILABLE');
  assert.equal(printRes.outcome, 'Failed');
  assert.equal(printRes.safeToRetry, false);
  assert.equal(printRes.requiresPhysicalVerification, false);
  assert.ok(printRes.requestId.length > 0);

  const statusRes = await getNativePrinterStatus({ branchId: BRANCH_ID, terminalId: TERMINAL_ID }, { win: {} });
  assert.equal(statusRes.ok, false);
  assert.equal(statusRes.code, 'BRIDGE_UNAVAILABLE');
});

test('Android WebView mock supports discover, configure, test-print, and print-job outcomes', async () => {
  const { win, sent } = createAndroidMock((req, w) => {
    if (req.action === 'discover') {
      w.__cafeNativePrintReceive(
        JSON.stringify({
          requestId: req.requestId,
          ok: true,
          transportKind: 'BluetoothClassic',
          devices: [
            { address: 'AA:BB:CC:DD:EE:FF', name: 'POS-80', transportKind: 'BluetoothClassic', bonded: true },
          ],
        }),
      );
      return;
    }
    if (req.action === 'configure') {
      w.__cafeNativePrintReceive({
        requestId: req.requestId,
        ok: true,
        configured: true,
        printerName: req.printerName ?? 'POS-80',
        printerAddress: req.printerAddress,
        paperWidthMm: req.paperWidthMm,
      });
      return;
    }
    if (req.action === 'test-print') {
      w.__cafeNativePrintReceive(
        JSON.stringify({
          requestId: req.requestId,
          ok: true,
          status: 'Delivered',
          attempts: 1,
          message: 'Test print delivered.',
        }),
      );
      return;
    }
    if (req.action === 'print-job') {
      const mode = req.jobId;
      if (mode === 'job-delivered') {
        w.__cafeNativePrintReceive(
          JSON.stringify({
            requestId: req.requestId,
            ok: true,
            outcome: 'Delivered',
            jobId: req.jobId,
            attempts: 1,
            message: 'Printed receipt.',
          }),
        );
      } else if (mode === 'job-uncertain') {
        // Even if host omits requiresPhysicalVerification or wrongly sets safeToRetry=true, client enforces safety invariant
        w.__cafeNativePrintReceive(
          JSON.stringify({
            requestId: req.requestId,
            ok: false,
            outcome: 'Uncertain',
            code: 'WRITE_INTERRUPTED',
            safeToRetry: true,
            message: 'Bluetooth socket dropped mid-write.',
          }),
        );
      } else if (mode === 'job-connect-failed') {
        w.__cafeNativePrintReceive(
          JSON.stringify({
            requestId: req.requestId,
            ok: false,
            outcome: 'Failed',
            code: 'CONNECT_FAILED',
            safeToRetry: true,
            requiresPhysicalVerification: false,
            message: 'Printer unreachable before write.',
          }),
        );
      } else if (mode === 'job-duplicate') {
        w.__cafeNativePrintReceive(
          JSON.stringify({
            requestId: req.requestId,
            ok: false,
            outcome: 'Failed',
            code: 'DUPLICATE_JOB',
            safeToRetry: false,
            message: 'Job already printed.',
          }),
        );
      } else if (mode === 'job-permission') {
        w.__cafeNativePrintReceive(
          JSON.stringify({
            requestId: req.requestId,
            ok: false,
            outcome: 'Failed',
            code: 'PERMISSION_DENIED',
            message: 'BLUETOOTH_CONNECT permission denied.',
          }),
        );
      }
    }
  });

  assert.deepEqual(getNativePrintBridgeAvailability(win), {
    available: true,
    platform: 'android-webview',
    transportKind: 'BluetoothClassic',
  });

  const discoverRes = await discoverNativePrinters({ branchId: BRANCH_ID, terminalId: TERMINAL_ID }, { win });
  assert.equal(discoverRes.ok, true);
  assert.equal(discoverRes.devices?.length, 1);
  assert.equal(discoverRes.devices?.[0].address, 'AA:BB:CC:DD:EE:FF');

  const configRes = await configureNativePrinter(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      printerName: 'Counter 80mm',
      paperWidthMm: 80,
    },
    { win },
  );
  assert.equal(configRes.ok, true);
  assert.equal(configRes.configured, true);
  assert.equal(configRes.paperWidthMm, 80);

  const testRes = await runNativeTestPrint(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      paperWidthMm: 58,
    },
    { win },
  );
  assert.equal(testRes.ok, true);
  assert.equal(testRes.outcome, 'Delivered');

  const delivered = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: 'job-delivered',
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      escPosBase64: ESC_POS_B64,
    },
    { win },
  );
  assert.equal(delivered.ok, true);
  assert.equal(delivered.outcome, 'Delivered');
  assert.equal(delivered.safeToRetry, false);
  assert.equal(delivered.requiresPhysicalVerification, false);

  const uncertain = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: 'job-uncertain',
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      escPosBase64: ESC_POS_B64,
    },
    { win },
  );
  assert.equal(uncertain.ok, false);
  assert.equal(uncertain.outcome, 'Uncertain');
  assert.equal(uncertain.safeToRetry, false);
  assert.equal(uncertain.requiresPhysicalVerification, true);

  const connectFailed = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: 'job-connect-failed',
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      escPosBase64: ESC_POS_B64,
    },
    { win },
  );
  assert.equal(connectFailed.ok, false);
  assert.equal(connectFailed.outcome, 'Failed');
  assert.equal(connectFailed.code, 'CONNECT_FAILED');
  assert.equal(connectFailed.safeToRetry, true);
  assert.equal(connectFailed.requiresPhysicalVerification, false);

  const duplicate = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: 'job-duplicate',
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      escPosBase64: ESC_POS_B64,
    },
    { win },
  );
  assert.equal(duplicate.ok, false);
  assert.equal(duplicate.code, 'DUPLICATE_JOB');
  assert.equal(duplicate.safeToRetry, false);
  assert.equal(duplicate.requiresPhysicalVerification, false);

  const denied = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: 'job-permission',
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      escPosBase64: ESC_POS_B64,
    },
    { win },
  );
  assert.equal(denied.ok, false);
  assert.equal(denied.code, 'PERMISSION_DENIED');
  assert.equal(denied.safeToRetry, true);

  assert.equal(sent.length, 8);
});

test('Windows WebView2 mock round-trip, concurrent correlation, and timeout/abort behavior', async () => {
  const { win, emit, listeners } = createWebView2Mock((req, postBack) => {
    if (req.action === 'status') {
      queueMicrotask(() =>
        postBack(
          JSON.stringify({
            requestId: req.requestId,
            ok: true,
            transportKind: 'WindowsQueue',
            configured: true,
            printerName: 'EPSON TM-T82',
            printerAddress: 'EPSON-TM-T82',
            paperWidthMm: 80,
          }),
        ),
      );
    } else if (req.action === 'discover') {
      queueMicrotask(() =>
        postBack(
          JSON.stringify({
            requestId: req.requestId,
            ok: true,
            transportKind: 'WindowsQueue',
            devices: [{ address: 'EPSON-TM-T82', name: 'EPSON TM-T82', transportKind: 'WindowsQueue', bonded: true }],
          }),
        ),
      );
    } else if (req.action === 'print-job' && req.jobId === JOB_ID) {
      queueMicrotask(() =>
        postBack(
          JSON.stringify({
            requestId: req.requestId,
            ok: true,
            status: 'Delivered',
            jobId: req.jobId,
            attempts: 1,
          }),
        ),
      );
    }
  });

  assert.deepEqual(getNativePrintBridgeAvailability(win), {
    available: true,
    platform: 'windows-webview2',
    transportKind: 'WindowsQueue',
  });

  const statusRes = await getNativePrinterStatus({ branchId: BRANCH_ID, terminalId: TERMINAL_ID }, { win });
  assert.equal(statusRes.ok, true);
  assert.equal(statusRes.printerName, 'EPSON TM-T82');
  assert.equal(statusRes.transportKind, 'WindowsQueue');

  const discoverRes = await discoverNativePrinters({ branchId: BRANCH_ID, terminalId: TERMINAL_ID }, { win });
  assert.equal(discoverRes.ok, true);
  assert.equal(discoverRes.devices?.[0].name, 'EPSON TM-T82');

  const printRes = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: JOB_ID,
      printerAddress: 'EPSON-TM-T82',
      escPosBase64: ESC_POS_B64,
    },
    { win },
  );
  assert.equal(printRes.ok, true);
  assert.equal(printRes.outcome, 'Delivered');
  assert.equal(listeners.size, 0);

  // Concurrent request correlation (out-of-order responses + unrelated frame)
  const slowWinMock = createWebView2Mock();
  const p1 = getNativePrinterStatus(
    { branchId: BRANCH_ID, terminalId: TERMINAL_ID, requestId: 'req-1' },
    { win: slowWinMock.win },
  );
  const p2 = dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: JOB_ID,
      printerAddress: 'EPSON-TM-T82',
      escPosBase64: ESC_POS_B64,
      requestId: 'req-2',
    },
    { win: slowWinMock.win },
  );

  // Unrelated message ignored
  slowWinMock.emit(JSON.stringify({ requestId: 'other-req', ok: false, code: 'NOPE' }));
  // Out-of-order: req-2 arrives before req-1
  slowWinMock.emit(JSON.stringify({ requestId: 'req-2', ok: true, outcome: 'Delivered', jobId: JOB_ID }));
  slowWinMock.emit(JSON.stringify({ requestId: 'req-1', ok: true, configured: false }));

  const [r1, r2] = await Promise.all([p1, p2]);
  assert.equal(r1.requestId, 'req-1');
  assert.equal(r1.configured, false);
  assert.equal(r2.requestId, 'req-2');
  assert.equal(r2.outcome, 'Delivered');
  assert.equal(slowWinMock.listeners.size, 0);

  // Timeout on print-job MUST surface Uncertain + requiresPhysicalVerification: true
  const silentWinMock = createWebView2Mock();
  const timeoutPrint = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: JOB_ID,
      printerAddress: 'EPSON-TM-T82',
      escPosBase64: ESC_POS_B64,
    },
    { win: silentWinMock.win, timeoutMs: 25 },
  );
  assert.equal(timeoutPrint.ok, false);
  assert.equal(timeoutPrint.code, 'TIMEOUT');
  assert.equal(timeoutPrint.outcome, 'Uncertain');
  assert.equal(timeoutPrint.safeToRetry, false);
  assert.equal(timeoutPrint.requiresPhysicalVerification, true);
  assert.equal(silentWinMock.listeners.size, 0);

  // Late response after timeout does not throw or leak
  emit(JSON.stringify({ requestId: timeoutPrint.requestId, ok: true }));

  // Timeout on non-printing action allows safeToRetry: true
  const timeoutStatus = await getNativePrinterStatus(
    { branchId: BRANCH_ID, terminalId: TERMINAL_ID },
    { win: silentWinMock.win, timeoutMs: 25 },
  );
  assert.equal(timeoutStatus.ok, false);
  assert.equal(timeoutStatus.code, 'TIMEOUT');
  assert.equal(timeoutStatus.outcome, 'Failed');
  assert.equal(timeoutStatus.safeToRetry, true);
  assert.equal(timeoutStatus.requiresPhysicalVerification, false);

  // AbortSignal mid-flight on print-job also surfaces Uncertain + requiresPhysicalVerification: true
  const ac = new AbortController();
  const abortPromise = dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: JOB_ID,
      printerAddress: 'EPSON-TM-T82',
      escPosBase64: ESC_POS_B64,
    },
    { win: silentWinMock.win, timeoutMs: 5000, signal: ac.signal },
  );
  ac.abort();
  const abortedRes = await abortPromise;
  assert.equal(abortedRes.ok, false);
  assert.equal(abortedRes.code, 'TIMEOUT');
  assert.equal(abortedRes.outcome, 'Uncertain');
  assert.equal(abortedRes.safeToRetry, false);
  assert.equal(abortedRes.requiresPhysicalVerification, true);
});

test('disallowed action is rejected client-side before touching native host', async () => {
  const android = createAndroidMock();
  const resAndroid = await invokeNativePrintBridge(
    {
      action: 'shell-exec',
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
    },
    { win: android.win },
  );
  assert.equal(resAndroid.ok, false);
  assert.equal(resAndroid.code, 'ACTION_DENIED');
  assert.equal(resAndroid.outcome, 'Failed');
  assert.equal(resAndroid.safeToRetry, false);
  assert.equal(resAndroid.requiresPhysicalVerification, false);
  assert.equal(android.sent.length, 0);

  const webview2 = createWebView2Mock();
  const resWin = await invokeNativePrintBridge(
    {
      action: 'raw-usb-write',
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
    },
    { win: webview2.win },
  );
  assert.equal(resWin.ok, false);
  assert.equal(resWin.code, 'ACTION_DENIED');
  assert.equal(webview2.sent.length, 0);
});

test('malformed host responses fail closed (ok: false)', async () => {
  // 1. Unparseable JSON string on Android during print-job
  const androidBadJson = createAndroidMock((_req, w) => {
    w.__cafeNativePrintReceive('{not-valid-json');
  });
  const resBadJson = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: JOB_ID,
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      escPosBase64: ESC_POS_B64,
    },
    { win: androidBadJson.win, timeoutMs: 200 },
  );
  assert.equal(resBadJson.ok, false);
  assert.equal(resBadJson.code, 'MALFORMED_RESPONSE');
  assert.equal(resBadJson.outcome, 'Uncertain');
  assert.equal(resBadJson.safeToRetry, false);
  assert.equal(resBadJson.requiresPhysicalVerification, true);

  // 2. Unparseable JSON string on Windows WebView2 during status
  const winBadJson = createWebView2Mock((_req, postBack) => {
    postBack('<<<invalid>>>');
  });
  const resWinBadJson = await getNativePrinterStatus(
    { branchId: BRANCH_ID, terminalId: TERMINAL_ID },
    { win: winBadJson.win, timeoutMs: 200 },
  );
  assert.equal(resWinBadJson.ok, false);
  assert.equal(resWinBadJson.code, 'MALFORMED_RESPONSE');
  assert.equal(resWinBadJson.outcome, 'Failed');

  // 3. Missing boolean ok
  const androidMissingOk = createAndroidMock((req, w) => {
    w.__cafeNativePrintReceive({ requestId: req.requestId, message: 'hi' });
  });
  const resMissingOk = await getNativePrinterStatus(
    { branchId: BRANCH_ID, terminalId: TERMINAL_ID },
    { win: androidMissingOk.win },
  );
  assert.equal(resMissingOk.ok, false);
  assert.equal(resMissingOk.code, 'MALFORMED_RESPONSE');

  // 4. Contradictory ok: false with outcome: 'Delivered'
  const androidContradictory = createAndroidMock((req, w) => {
    w.__cafeNativePrintReceive({ requestId: req.requestId, ok: false, outcome: 'Delivered' });
  });
  const resContradictory = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: JOB_ID,
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      escPosBase64: ESC_POS_B64,
    },
    { win: androidContradictory.win },
  );
  assert.equal(resContradictory.ok, false);
  assert.equal(resContradictory.code, 'MALFORMED_RESPONSE');
  assert.equal(resContradictory.outcome, 'Uncertain');
  assert.equal(resContradictory.requiresPhysicalVerification, true);

  // 5. Invalid devices payload on discover
  const androidBadDevices = createAndroidMock((req, w) => {
    w.__cafeNativePrintReceive({ requestId: req.requestId, ok: true, devices: 'not-an-array' });
  });
  const resBadDevices = await discoverNativePrinters(
    { branchId: BRANCH_ID, terminalId: TERMINAL_ID },
    { win: androidBadDevices.win },
  );
  assert.equal(resBadDevices.ok, false);
  assert.equal(resBadDevices.code, 'MALFORMED_RESPONSE');

  // 6. Invalid pendingUncertainJobIds payload on status
  const androidBadPending = createAndroidMock((req, w) => {
    w.__cafeNativePrintReceive({
      requestId: req.requestId,
      ok: true,
      pendingUncertainJobIds: ['valid-id', 123],
    });
  });
  const resBadPending = await getNativePrinterStatus(
    { branchId: BRANCH_ID, terminalId: TERMINAL_ID },
    { win: androidBadPending.win },
  );
  assert.equal(resBadPending.ok, false);
  assert.equal(resBadPending.code, 'MALFORMED_RESPONSE');
});

test('Android WebMessageListener round-trip, authority metadata, reprint fields, profile gating, and timeout', async () => {
  assert.ok(DEFAULT_TIMEOUT_MS >= 35_000);

  const pendingJob = '33333333-3333-4333-8333-333333333333';
  const { win, sent, listeners } = createAndroidWebMessageMock((req, postBack) => {
    if (req.action === 'status') {
      queueMicrotask(() =>
        postBack(
          JSON.stringify({
            requestId: req.requestId,
            ok: true,
            transportKind: 'BluetoothClassic',
            configured: true,
            authorityVerified: true,
            pendingUncertainJobIds: [pendingJob],
          }),
        ),
      );
      return;
    }
    if (req.action === 'print-job') {
      queueMicrotask(() =>
        postBack(
          JSON.stringify({
            requestId: req.requestId,
            ok: true,
            outcome: 'Delivered',
            jobId: req.jobId,
            attempts: 1,
          }),
        ),
      );
    }
  });

  assert.deepEqual(getNativePrintBridgeAvailability(win), {
    available: true,
    platform: 'android-webview',
    transportKind: 'BluetoothClassic',
  });

  // 1. status preserves authorityVerified and pendingUncertainJobIds over WebMessageListener
  const statusRes = await getNativePrinterStatus(
    { branchId: BRANCH_ID, terminalId: TERMINAL_ID, apiProfile: 'business' },
    { win },
  );
  assert.equal(statusRes.ok, true);
  assert.equal(statusRes.authorityVerified, true);
  assert.deepEqual(statusRes.pendingUncertainJobIds, [pendingJob]);
  assert.equal(win.__cafeNativePrintReceive, undefined);
  assert.equal(listeners.size, 0);

  // 2. isReprint and copyNumber are forwarded in serialized print-job payload
  const reprintRes = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: JOB_ID,
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      escPosBase64: ESC_POS_B64,
      isReprint: true,
      copyNumber: 2,
      apiProfile: 'business',
    },
    { win },
  );
  assert.equal(reprintRes.ok, true);
  assert.equal(reprintRes.outcome, 'Delivered');
  assert.equal(sent[1].isReprint, true);
  assert.equal(sent[1].copyNumber, 2);
  assert.equal(sent[1].apiProfile, 'business');
  assert.equal(listeners.size, 0);

  // 3. restricted apiProfile fails closed with AUTHORITY_DENIED before touching native host
  const restrictedRes = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: JOB_ID,
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      escPosBase64: ESC_POS_B64,
      apiProfile: 'restricted',
    },
    { win },
  );
  assert.equal(restrictedRes.ok, false);
  assert.equal(restrictedRes.code, 'AUTHORITY_DENIED');
  assert.equal(restrictedRes.outcome, 'Failed');
  assert.equal(restrictedRes.safeToRetry, false);
  assert.equal(sent.length, 2);

  // 4. explicit timeout override on WebMessageListener still triggers Uncertain on print-job and cleans up listener
  const silentAndroid = createAndroidWebMessageMock();
  const timeoutRes = await dispatchNativePrintJob(
    {
      branchId: BRANCH_ID,
      terminalId: TERMINAL_ID,
      jobId: JOB_ID,
      printerAddress: 'AA:BB:CC:DD:EE:FF',
      escPosBase64: ESC_POS_B64,
    },
    { win: silentAndroid.win, timeoutMs: 25 },
  );
  assert.equal(timeoutRes.ok, false);
  assert.equal(timeoutRes.code, 'TIMEOUT');
  assert.equal(timeoutRes.outcome, 'Uncertain');
  assert.equal(timeoutRes.safeToRetry, false);
  assert.equal(timeoutRes.requiresPhysicalVerification, true);
  assert.equal(silentAndroid.listeners.size, 0);
});

test('explicit non-retryable pre-print codes fail closed and PERMISSION_DENIED is retryable across actions', async () => {
  const nonRetryableCodes = [
    'INVALID_ADDRESS',
    'SESSION_UNVERIFIED',
    'AUTHORITY_DENIED',
    'JOB_UNVERIFIED',
    'JOB_NOT_PENDING',
    'DETACHED',
    'FRAME_DENIED',
    'CANCELLED',
  ];

  for (const code of nonRetryableCodes) {
    const mock = createAndroidWebMessageMock((req, postBack) => {
      queueMicrotask(() =>
        postBack(
          JSON.stringify({
            requestId: req.requestId,
            ok: false,
            code,
            safeToRetry: true, // client must override non-retryable codes to safeToRetry: false
          }),
        ),
      );
    });
    const res = await dispatchNativePrintJob(
      {
        branchId: BRANCH_ID,
        terminalId: TERMINAL_ID,
        jobId: JOB_ID,
        printerAddress: 'AA:BB:CC:DD:EE:FF',
        escPosBase64: ESC_POS_B64,
      },
      { win: mock.win },
    );
    assert.equal(res.ok, false);
    assert.equal(res.code, code);
    assert.equal(res.outcome, 'Failed');
    assert.equal(res.safeToRetry, false, `${code} must have safeToRetry=false`);
    assert.equal(res.requiresPhysicalVerification, false);
  }

  // PERMISSION_DENIED on discover also surfaces safeToRetry: true
  const permDiscoverMock = createAndroidMock((req, w) => {
    w.__cafeNativePrintReceive(
      JSON.stringify({
        requestId: req.requestId,
        ok: false,
        outcome: 'Failed',
        code: 'PERMISSION_DENIED',
      }),
    );
  });
  const permDiscoverRes = await discoverNativePrinters(
    { branchId: BRANCH_ID, terminalId: TERMINAL_ID },
    { win: permDiscoverMock.win },
  );
  assert.equal(permDiscoverRes.ok, false);
  assert.equal(permDiscoverRes.code, 'PERMISSION_DENIED');
  assert.equal(permDiscoverRes.safeToRetry, true);
});
