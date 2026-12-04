export type NativeBridgePlatform = 'android-webview' | 'windows-webview2' | 'browser';

export type NativeTransportKind = 'BluetoothClassic' | 'WindowsQueue' | 'None';

export type NativePrintAction = 'status' | 'discover' | 'configure' | 'test-print' | 'print-job';

export type NativePrintOutcome = 'Delivered' | 'Failed' | 'Uncertain';

export type NativeApiProfile = 'business' | 'qualification' | 'operational' | 'restricted';

export type NativeBridgeAvailability = {
  available: boolean;
  platform: NativeBridgePlatform;
  transportKind: NativeTransportKind;
  reason?: string;
};

export type NativePrinterDevice = {
  address: string;
  name: string;
  transportKind: string;
  bonded: boolean;
};

export type NativePrintBridgeRequest = {
  requestId?: string;
  action: NativePrintAction;
  branchId: string;
  terminalId: string;
  apiProfile?: NativeApiProfile;
  jobId?: string;
  printerAddress?: string;
  printerName?: string;
  paperWidthMm?: 80 | 58;
  escPosBase64?: string;
  requestCashDrawerKick?: boolean;
  isReprint?: boolean;
  copyNumber?: number;
};

export type NativePrintBridgeResponse = {
  ok: boolean;
  requestId: string;
  code: string;
  message: string;
  safeToRetry: boolean;
  requiresPhysicalVerification: boolean;
  outcome: NativePrintOutcome;
  transportKind?: NativeTransportKind | string;
  configured?: boolean;
  printerName?: string;
  printerAddress?: string;
  paperWidthMm?: number;
  devices?: NativePrinterDevice[];
  jobId?: string;
  attempts?: number;
  authorityVerified?: boolean;
  pendingUncertainJobIds?: string[];
};

export type NativePrintInvokeOptions = {
  timeoutMs?: number;
  signal?: AbortSignal;
  win?: Window;
};

const ALLOWED_ACTIONS: ReadonlySet<string> = new Set<NativePrintAction>([
  'status',
  'discover',
  'configure',
  'test-print',
  'print-job',
]);

export const DEFAULT_TIMEOUT_MS = 40_000;

const UNAVAILABLE_REASON =
  'Native thermal printer bridge is only available inside the Cafe ERP Android or Windows application.';

const NON_RETRYABLE_CODES: ReadonlySet<string> = new Set([
  'ACTION_DENIED',
  'ORIGIN_DENIED',
  'BRANCH_MISMATCH',
  'TERMINAL_MISMATCH',
  'DUPLICATE_JOB',
  'DRAWER_KICK_DISABLED',
  'UNAUTHORIZED_DRAWER_KICK',
  'BRIDGE_UNAVAILABLE',
  'PRINTER_NOT_PAIRED',
  'PRINTER_NOT_CONFIGURED',
  'PRINTER_MISMATCH',
  'INVALID_REQUEST',
  'INVALID_PRINTER',
  'INVALID_ADDRESS',
  'INVALID_WIDTH',
  'JOB_ID_REQUIRED',
  'PAYLOAD_REQUIRED',
  'INVALID_BASE64',
  'PAYLOAD_BOUNDS',
  'MALFORMED_JSON',
  'MALFORMED_RESPONSE',
  'SESSION_UNVERIFIED',
  'AUTHORITY_DENIED',
  'JOB_UNVERIFIED',
  'JOB_NOT_PENDING',
  'DETACHED',
  'FRAME_DENIED',
  'CANCELLED',
]);

const KNOWN_PRE_PRINT_FAILURE_CODES: ReadonlySet<string> = new Set([
  ...NON_RETRYABLE_CODES,
  'PERMISSION_DENIED',
  'CONNECT_FAILED',
  'DISCONNECTED',
  'OUT_OF_PAPER',
  'COVER_OPEN',
  'TRANSPORT_UNAVAILABLE',
]);

type MessageEventHost = {
  postMessage: (payload: string) => void;
  addEventListener: (type: string, listener: (event: unknown) => void) => void;
  removeEventListener?: (type: string, listener: (event: unknown) => void) => void;
};

type AndroidPrintHost = {
  postMessage: (payload: string) => void;
  addEventListener?: (type: string, listener: (event: unknown) => void) => void;
  removeEventListener?: (type: string, listener: (event: unknown) => void) => void;
};

type WebView2Host = MessageEventHost;

type AndroidReceiverFn = ((raw: unknown) => void) & {
  listeners?: Map<string, (raw: unknown) => void>;
};

type BridgeWindow = Window & {
  __cafeAndroidPrintHost?: Partial<AndroidPrintHost>;
  __cafeNativePrintHost?: unknown;
  __cafeNativePrintReceive?: AndroidReceiverFn;
  chrome?: {
    webview?: Partial<WebView2Host>;
  };
};

const activeMessageHostListeners = new WeakMap<object, number>();

function resolveWindow(win?: Window): BridgeWindow | undefined {
  if (win !== undefined) return win as BridgeWindow;
  return typeof globalThis.window !== 'undefined' ? (globalThis.window as BridgeWindow) : undefined;
}

function isPrintAction(action: string): boolean {
  return action === 'print-job' || action === 'test-print';
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

function buildMalformedResponse(
  requestId: string,
  action: NativePrintAction,
  reason: string,
): NativePrintBridgeResponse {
  const printing = isPrintAction(action);
  return {
    ok: false,
    requestId,
    code: 'MALFORMED_RESPONSE',
    message: reason,
    outcome: printing ? 'Uncertain' : 'Failed',
    safeToRetry: false,
    requiresPhysicalVerification: printing,
  };
}

function normalizeDevices(rawDevices: unknown): NativePrinterDevice[] | null {
  if (!Array.isArray(rawDevices)) return null;
  const devices: NativePrinterDevice[] = [];
  for (const item of rawDevices) {
    if (!isPlainObject(item) || typeof item.address !== 'string' || typeof item.name !== 'string') {
      return null;
    }
    devices.push({
      address: item.address,
      name: item.name,
      transportKind: typeof item.transportKind === 'string' ? item.transportKind : 'None',
      bonded: Boolean(item.bonded),
    });
  }
  return devices;
}

function normalizeResponse(
  raw: unknown,
  expectedRequestId: string,
  action: NativePrintAction,
): NativePrintBridgeResponse {
  if (!isPlainObject(raw)) {
    return buildMalformedResponse(expectedRequestId, action, 'Malformed response payload from native print bridge.');
  }

  if (typeof raw.ok !== 'boolean') {
    return buildMalformedResponse(
      expectedRequestId,
      action,
      'Malformed response from native print bridge: missing boolean ok.',
    );
  }

  const printing = isPrintAction(action);
  const rawOutcome = raw.outcome ?? raw.status;
  let outcome: NativePrintOutcome;

  if (rawOutcome !== undefined) {
    if (rawOutcome !== 'Delivered' && rawOutcome !== 'Failed' && rawOutcome !== 'Uncertain') {
      return buildMalformedResponse(
        expectedRequestId,
        action,
        'Malformed response from native print bridge: invalid outcome.',
      );
    }
    outcome = rawOutcome;
  } else if (raw.ok) {
    outcome = 'Delivered';
  } else if (printing) {
    const rawCode = typeof raw.code === 'string' ? raw.code.trim() : typeof raw.errorCode === 'string' ? raw.errorCode.trim() : '';
    if (raw.requiresPhysicalVerification === true) {
      outcome = 'Uncertain';
    } else if (rawCode && KNOWN_PRE_PRINT_FAILURE_CODES.has(rawCode)) {
      outcome = 'Failed';
    } else {
      outcome = 'Uncertain';
    }
  } else {
    outcome = 'Failed';
  }

  if (raw.ok && outcome !== 'Delivered') {
    return buildMalformedResponse(
      expectedRequestId,
      action,
      'Malformed response from native print bridge: ok=true conflicts with non-Delivered outcome.',
    );
  }
  if (!raw.ok && outcome === 'Delivered') {
    return buildMalformedResponse(
      expectedRequestId,
      action,
      'Malformed response from native print bridge: ok=false conflicts with Delivered outcome.',
    );
  }

  let devices: NativePrinterDevice[] | undefined;
  if (raw.devices !== undefined) {
    const normalized = normalizeDevices(raw.devices);
    if (normalized === null) {
      return buildMalformedResponse(
        expectedRequestId,
        action,
        'Malformed response from native print bridge: invalid devices list.',
      );
    }
    devices = normalized;
  }

  const rawCode =
    typeof raw.code === 'string' && raw.code.trim()
      ? raw.code.trim()
      : typeof raw.errorCode === 'string' && raw.errorCode.trim()
        ? raw.errorCode.trim()
        : '';

  const code =
    rawCode || (raw.ok ? 'OK' : outcome === 'Uncertain' ? 'PRINT_UNCERTAIN' : 'BRIDGE_ERROR');

  const rawMessage = typeof raw.message === 'string' ? raw.message.trim() : '';
  const message =
    rawMessage ||
    (raw.ok
      ? 'OK'
      : outcome === 'Uncertain'
        ? 'Thermal print outcome is uncertain. Verify the physical printer before retrying.'
        : 'Native thermal print bridge request failed.');

  // Never permit automatic retry on success or Uncertain outcomes, or on non-retryable codes.
  let safeToRetry: boolean;
  if (raw.ok || outcome === 'Uncertain' || NON_RETRYABLE_CODES.has(code)) {
    safeToRetry = false;
  } else if (typeof raw.safeToRetry === 'boolean') {
    safeToRetry = raw.safeToRetry;
  } else if (printing) {
    safeToRetry = code === 'CONNECT_FAILED' || code === 'DISCONNECTED' || code === 'PERMISSION_DENIED';
  } else {
    safeToRetry = code === 'TIMEOUT' || code === 'BRIDGE_TRANSPORT_ERROR' || code === 'PERMISSION_DENIED';
  }

  const requiresPhysicalVerification =
    outcome === 'Uncertain'
      ? true
      : raw.ok
        ? false
        : typeof raw.requiresPhysicalVerification === 'boolean'
          ? raw.requiresPhysicalVerification
          : false;

  const response: NativePrintBridgeResponse = {
    ok: raw.ok,
    requestId: expectedRequestId,
    code,
    message,
    safeToRetry,
    requiresPhysicalVerification,
    outcome,
  };

  if (typeof raw.transportKind === 'string' && raw.transportKind.trim()) {
    response.transportKind = raw.transportKind.trim();
  }
  if (typeof raw.configured === 'boolean') {
    response.configured = raw.configured;
  }
  if (typeof raw.printerName === 'string') {
    response.printerName = raw.printerName;
  }
  if (typeof raw.printerAddress === 'string') {
    response.printerAddress = raw.printerAddress;
  }
  if (typeof raw.paperWidthMm === 'number' && Number.isFinite(raw.paperWidthMm)) {
    response.paperWidthMm = raw.paperWidthMm;
  }
  if (devices !== undefined) {
    response.devices = devices;
  }
  if (typeof raw.jobId === 'string') {
    response.jobId = raw.jobId;
  }
  if (typeof raw.attempts === 'number' && Number.isFinite(raw.attempts)) {
    response.attempts = raw.attempts;
  }
  if (typeof raw.authorityVerified === 'boolean') {
    response.authorityVerified = raw.authorityVerified;
  }
  if (raw.pendingUncertainJobIds !== undefined) {
    if (
      !Array.isArray(raw.pendingUncertainJobIds) ||
      raw.pendingUncertainJobIds.some((id) => typeof id !== 'string' || !id.trim())
    ) {
      return buildMalformedResponse(
        expectedRequestId,
        action,
        'Malformed response from native print bridge: invalid pendingUncertainJobIds list.',
      );
    }
    response.pendingUncertainJobIds = [...raw.pendingUncertainJobIds];
  }

  return response;
}

function attachMessageEventHost(params: {
  host: MessageEventHost;
  platformLabel: string;
  requestId: string;
  action: NativePrintAction;
  finish: (response: NativePrintBridgeResponse) => void;
}): () => void {
  const { host, platformLabel, requestId, action, finish } = params;
  const currentCount = activeMessageHostListeners.get(host) ?? 0;
  activeMessageHostListeners.set(host, currentCount + 1);

  const onMessage = (event: unknown) => {
    const rawData =
      event !== null && typeof event === 'object' && 'data' in event
        ? (event as { data: unknown }).data
        : event;

    let parsed: unknown = rawData;
    if (typeof rawData === 'string') {
      try {
        parsed = JSON.parse(rawData);
      } catch {
        if ((activeMessageHostListeners.get(host) ?? 0) === 1) {
          finish(
            buildMalformedResponse(
              requestId,
              action,
              `Malformed JSON response from ${platformLabel} print bridge.`,
            ),
          );
        }
        return;
      }
    }

    if (!isPlainObject(parsed)) {
      if ((activeMessageHostListeners.get(host) ?? 0) === 1) {
        finish(
          buildMalformedResponse(
            requestId,
            action,
            `Malformed response payload from ${platformLabel} print bridge.`,
          ),
        );
      }
      return;
    }

    const incomingId = typeof parsed.requestId === 'string' ? parsed.requestId.trim() : '';
    if (incomingId) {
      if (incomingId === requestId) {
        finish(normalizeResponse(parsed, requestId, action));
      }
      return;
    }

    if ((activeMessageHostListeners.get(host) ?? 0) === 1) {
      finish(
        buildMalformedResponse(
          requestId,
          action,
          `Malformed response from ${platformLabel} print bridge: missing requestId.`,
        ),
      );
    }
  };

  host.addEventListener('message', onMessage);

  return () => {
    const next = Math.max(0, (activeMessageHostListeners.get(host) ?? 1) - 1);
    if (next === 0) {
      activeMessageHostListeners.delete(host);
    } else {
      activeMessageHostListeners.set(host, next);
    }
    host.removeEventListener?.('message', onMessage);
  };
}

function getOrInstallAndroidReceiver(win: BridgeWindow): Map<string, (raw: unknown) => void> {
  const existing = win.__cafeNativePrintReceive;
  if (typeof existing === 'function' && existing.listeners instanceof Map) {
    return existing.listeners;
  }

  const listeners = new Map<string, (raw: unknown) => void>();
  const receiver: AndroidReceiverFn = (raw: unknown) => {
    let parsed: unknown = raw;
    if (typeof raw === 'string') {
      try {
        parsed = JSON.parse(raw);
      } catch {
        if (listeners.size === 1) {
          const entry = listeners.entries().next().value;
          if (entry) {
            const [soleId, resolver] = entry;
            listeners.delete(soleId);
            resolver({ __malformedJson: true });
          }
        }
        return;
      }
    }

    if (!isPlainObject(parsed)) {
      if (listeners.size === 1) {
        const entry = listeners.entries().next().value;
        if (entry) {
          const [soleId, resolver] = entry;
          listeners.delete(soleId);
          resolver(parsed);
        }
      }
      return;
    }

    const reqId = typeof parsed.requestId === 'string' ? parsed.requestId.trim() : '';
    if (reqId) {
      const resolver = listeners.get(reqId);
      if (resolver) {
        listeners.delete(reqId);
        resolver(parsed);
      }
      return;
    }

    if (listeners.size === 1) {
      const entry = listeners.entries().next().value;
      if (entry) {
        const [soleId, resolver] = entry;
        listeners.delete(soleId);
        resolver(parsed);
      }
    }
  };

  receiver.listeners = listeners;
  win.__cafeNativePrintReceive = receiver;
  return listeners;
}

export function getNativePrintBridgeAvailability(win?: Window): NativeBridgeAvailability {
  const targetWin = resolveWindow(win);
  if (!targetWin) {
    return {
      available: false,
      platform: 'browser',
      transportKind: 'None',
      reason: UNAVAILABLE_REASON,
    };
  }

  if (typeof targetWin.__cafeAndroidPrintHost?.postMessage === 'function') {
    return {
      available: true,
      platform: 'android-webview',
      transportKind: 'BluetoothClassic',
    };
  }

  if (
    targetWin.__cafeNativePrintHost === 'windows-webview2' &&
    typeof targetWin.chrome?.webview?.postMessage === 'function' &&
    typeof targetWin.chrome?.webview?.addEventListener === 'function'
  ) {
    return {
      available: true,
      platform: 'windows-webview2',
      transportKind: 'WindowsQueue',
    };
  }

  return {
    available: false,
    platform: 'browser',
    transportKind: 'None',
    reason: UNAVAILABLE_REASON,
  };
}

export function invokeNativePrintBridge(
  request: NativePrintBridgeRequest,
  options?: NativePrintInvokeOptions,
): Promise<NativePrintBridgeResponse> {
  const requestId = request?.requestId?.trim() || globalThis.crypto.randomUUID();

  if (!request || typeof request.action !== 'string' || !ALLOWED_ACTIONS.has(request.action)) {
    return Promise.resolve({
      ok: false,
      requestId,
      code: 'ACTION_DENIED',
      outcome: 'Failed',
      message: `Native print bridge action '${String(request?.action ?? '')}' is not permitted.`,
      safeToRetry: false,
      requiresPhysicalVerification: false,
    });
  }

  if (request.action === 'print-job' && request.apiProfile === 'restricted') {
    return Promise.resolve({
      ok: false,
      requestId,
      code: 'AUTHORITY_DENIED',
      outcome: 'Failed',
      message: "Native thermal 'print-job' is denied when apiProfile is 'restricted'.",
      safeToRetry: false,
      requiresPhysicalVerification: false,
    });
  }

  const action = request.action;
  const printing = isPrintAction(action);
  const targetWin = resolveWindow(options?.win);
  const availability = getNativePrintBridgeAvailability(targetWin);

  if (!availability.available || !targetWin) {
    return Promise.resolve({
      ok: false,
      requestId,
      code: 'BRIDGE_UNAVAILABLE',
      outcome: 'Failed',
      safeToRetry: false,
      requiresPhysicalVerification: false,
      message: availability.reason ?? UNAVAILABLE_REASON,
    });
  }

  const signal = options?.signal;
  if (signal?.aborted) {
    return Promise.resolve({
      ok: false,
      requestId,
      code: 'TIMEOUT',
      outcome: printing ? 'Uncertain' : 'Failed',
      safeToRetry: !printing,
      requiresPhysicalVerification: printing,
      message: printing
        ? 'Native thermal print request was aborted. Verify physical printer output before retrying.'
        : 'Native thermal print bridge request was aborted.',
    });
  }

  const timeoutMs =
    typeof options?.timeoutMs === 'number' && Number.isFinite(options.timeoutMs) && options.timeoutMs > 0
      ? options.timeoutMs
      : DEFAULT_TIMEOUT_MS;

  const wirePayload: NativePrintBridgeRequest = {
    ...request,
    requestId,
    paperWidthMm: request.paperWidthMm ?? 80,
  };
  if (typeof request.isReprint === 'boolean') {
    wirePayload.isReprint = request.isReprint;
  } else {
    delete wirePayload.isReprint;
  }
  if (typeof request.copyNumber === 'number' && Number.isFinite(request.copyNumber)) {
    wirePayload.copyNumber = request.copyNumber;
  } else {
    delete wirePayload.copyNumber;
  }

  return new Promise<NativePrintBridgeResponse>((resolve) => {
    let settled = false;
    let timerId: ReturnType<typeof setTimeout> | undefined;
    let cleanupChannel = () => {};

    const onAbort = () => {
      finish({
        ok: false,
        requestId,
        code: 'TIMEOUT',
        outcome: printing ? 'Uncertain' : 'Failed',
        safeToRetry: !printing,
        requiresPhysicalVerification: printing,
        message: printing
          ? 'Native thermal print request was aborted before confirmation. Verify physical printer output before retrying.'
          : 'Native thermal print bridge request was aborted.',
      });
    };

    const finish = (response: NativePrintBridgeResponse) => {
      if (settled) return;
      settled = true;
      if (timerId !== undefined) {
        globalThis.clearTimeout(timerId);
      }
      signal?.removeEventListener('abort', onAbort);
      cleanupChannel();
      resolve(response);
    };

    timerId = globalThis.setTimeout(() => {
      finish({
        ok: false,
        requestId,
        code: 'TIMEOUT',
        outcome: printing ? 'Uncertain' : 'Failed',
        safeToRetry: !printing,
        requiresPhysicalVerification: printing,
        message: printing
          ? `Native thermal print request timed out after ${timeoutMs}ms. Verify physical printer output before retrying.`
          : `Native thermal print bridge request timed out after ${timeoutMs}ms.`,
      });
    }, timeoutMs);

    signal?.addEventListener('abort', onAbort, { once: true });

    if (availability.platform === 'android-webview') {
      const androidHost = targetWin.__cafeAndroidPrintHost!;
      if (typeof androidHost.addEventListener === 'function') {
        cleanupChannel = attachMessageEventHost({
          host: androidHost as MessageEventHost,
          platformLabel: 'Android',
          requestId,
          action,
          finish,
        });
      } else {
        const listeners = getOrInstallAndroidReceiver(targetWin);
        listeners.set(requestId, (raw) => {
          if (isPlainObject(raw) && raw.__malformedJson === true) {
            finish(
              buildMalformedResponse(
                requestId,
                action,
                'Malformed JSON response from Android thermal print bridge.',
              ),
            );
            return;
          }
          finish(normalizeResponse(raw, requestId, action));
        });
        cleanupChannel = () => {
          listeners.delete(requestId);
        };
      }

      try {
        androidHost.postMessage!(JSON.stringify(wirePayload));
      } catch (err) {
        finish({
          ok: false,
          requestId,
          code: 'BRIDGE_TRANSPORT_ERROR',
          outcome: 'Failed',
          safeToRetry: false,
          requiresPhysicalVerification: false,
          message: err instanceof Error ? err.message : 'Failed to post message to Android print host.',
        });
      }
      return;
    }

    const webview = targetWin.chrome!.webview! as MessageEventHost;
    cleanupChannel = attachMessageEventHost({
      host: webview,
      platformLabel: 'Windows WebView2',
      requestId,
      action,
      finish,
    });

    try {
      webview.postMessage(JSON.stringify(wirePayload));
    } catch (err) {
      finish({
        ok: false,
        requestId,
        code: 'BRIDGE_TRANSPORT_ERROR',
        outcome: 'Failed',
        safeToRetry: false,
        requiresPhysicalVerification: false,
        message: err instanceof Error ? err.message : 'Failed to post message to Windows WebView2 print host.',
      });
    }
  });
}

export function getNativePrinterStatus(
  params: {
    branchId: string;
    terminalId: string;
    apiProfile?: NativeApiProfile;
    requestId?: string;
  },
  options?: NativePrintInvokeOptions,
): Promise<NativePrintBridgeResponse> {
  return invokeNativePrintBridge({ ...params, action: 'status' }, options);
}

export function discoverNativePrinters(
  params: {
    branchId: string;
    terminalId: string;
    apiProfile?: NativeApiProfile;
    requestId?: string;
  },
  options?: NativePrintInvokeOptions,
): Promise<NativePrintBridgeResponse> {
  return invokeNativePrintBridge({ ...params, action: 'discover' }, options);
}

export function configureNativePrinter(
  params: {
    branchId: string;
    terminalId: string;
    printerAddress: string;
    printerName?: string;
    paperWidthMm?: 80 | 58;
    apiProfile?: NativeApiProfile;
    requestId?: string;
  },
  options?: NativePrintInvokeOptions,
): Promise<NativePrintBridgeResponse> {
  return invokeNativePrintBridge({ ...params, action: 'configure' }, options);
}

export function runNativeTestPrint(
  params: {
    branchId: string;
    terminalId: string;
    printerAddress: string;
    printerName?: string;
    paperWidthMm?: 80 | 58;
    apiProfile?: NativeApiProfile;
    requestId?: string;
  },
  options?: NativePrintInvokeOptions,
): Promise<NativePrintBridgeResponse> {
  return invokeNativePrintBridge({ ...params, action: 'test-print' }, options);
}

export function dispatchNativePrintJob(
  params: {
    branchId: string;
    terminalId: string;
    jobId: string;
    printerAddress: string;
    escPosBase64?: string;
    printerName?: string;
    paperWidthMm?: 80 | 58;
    requestCashDrawerKick?: boolean;
    isReprint?: boolean;
    copyNumber?: number;
    apiProfile?: NativeApiProfile;
    requestId?: string;
  },
  options?: NativePrintInvokeOptions,
): Promise<NativePrintBridgeResponse> {
  return invokeNativePrintBridge({ ...params, action: 'print-job' }, options);
}
