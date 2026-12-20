/**
 * Host half of Screenshot to chat — native overlay edition.
 *
 * Registers one authenticated, POST-only route. The route starts the bundled
 * `overlay.exe` helper, which captures the virtual desktop into memory, shows
 * a borderless top-most selection window over the frozen image, and returns
 * only the chosen rectangle as PNG bytes on stdout. The request JSON goes in
 * on stdin; no screenshot, crop or configuration touches the disk. The
 * DeepSeek Harness window is never resized or put into full screen: the
 * overlay is a separate top-level window, like the capture surfaces of
 * ShareX, Greenshot and Flameshot.
 *
 * Request body: `{ hideWindow: boolean, labels: { ... } }`, where labels
 * carry the localised overlay text (title, hints, shape tool names, history
 * actions and the cancel/confirm buttons). A request stays open while the
 * user is selecting and annotating; cancelling returns
 * `{ ok: true, cancelled: true }`.
 * Confirming also puts the crop on the Windows clipboard inside the helper;
 * the response's `clipboardCopied` says whether that succeeded. A clipboard
 * failure never discards the crop.
 */
import { spawn } from 'node:child_process'
import { existsSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

export const name = 'dsh-screenshot'
export const inject = ['webServer']

const HERE = dirname(fileURLToPath(import.meta.url))
const HELPER = join(HERE, 'overlay.exe')
const ROUTE = '/api/dsh-screenshot/capture'
const PNG_SIGNATURE = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])
const LABEL_KEYS = [
  'title', 'hintDrag', 'hintAnnotate', 'hintReady', 'cancel', 'confirm',
  'toolRect', 'toolEllipse', 'toolLine', 'toolArrow', 'toolPen',
  'undo', 'redo', 'clearShapes', 'reselect', 'strokeWidth',
]
const CLIPBOARD_FAILURE_MARKER = 'DSH_SCREENSHOT_CLIPBOARD_FAILED:'

let selectionOpen = false

function failure(code, message, status) {
  const error = new Error(message)
  error.code = code
  error.status = status
  return error
}

/** Read pixel dimensions from a PNG IHDR chunk without decoding the image. */
function pngSize(png) {
  if (png.length < 24 || !png.subarray(0, 8).equals(PNG_SIGNATURE)) {
    throw failure('capture-failed', 'The selected region was not produced as a PNG image.', 500)
  }
  const width = png.readUInt32BE(16)
  const height = png.readUInt32BE(20)
  if (width <= 0 || height <= 0) {
    throw failure('capture-failed', 'The selected region is empty.', 500)
  }
  return { width, height }
}

function cleanLabels(value) {
  const labels = {}
  if (value && typeof value === 'object' && !Array.isArray(value)) {
    for (const key of LABEL_KEYS) {
      if (typeof value[key] === 'string' && value[key].length > 0) {
        labels[key] = value[key].slice(0, 200)
      }
    }
  }
  return labels
}

function cleanDetail(...parts) {
  return parts.filter(Boolean).join('\n').replace(/[\u0000-\u0008\u000b\u000c\u000e-\u001f]+/g, ' ').replace(/\s+/g, ' ').trim().slice(0, 300)
}

/**
 * Separate the helper's normal diagnostics from an optional clipboard warning.
 * The helper prints a marked stderr line when the crop was produced but could
 * not be put on the clipboard, and still exits 0 with the PNG on stdout.
 */
function readHelperDiagnostics(stderr) {
  const lines = []
  let clipboardFailed = false
  let clipboardError = ''
  for (const raw of String(stderr || '').split(/\r?\n/)) {
    const line = raw.trim()
    if (!line) continue
    if (line.startsWith(CLIPBOARD_FAILURE_MARKER)) {
      clipboardFailed = true
      clipboardError = cleanDetail(line.slice(CLIPBOARD_FAILURE_MARKER.length))
    } else {
      lines.push(line)
    }
  }
  return { detail: cleanDetail(lines.join('\n')), clipboardFailed, clipboardError }
}

/**
 * Run overlay.exe to completion: request JSON in on stdin, cropped PNG bytes
 * out on stdout. No timeout, because the user can take as long as needed to
 * select. A zero-length stdout with exit code 0 means the selection was
 * cancelled.
 */
function runOverlay(payload) {
  return new Promise((resolve, reject) => {
    let child
    try {
      child = spawn(HELPER, [], {
        windowsHide: true,
        stdio: ['pipe', 'pipe', 'pipe'],
      })
    } catch (error) {
      reject(failure('spawn-failed', error instanceof Error ? error.message : 'The native screenshot helper could not be started.', 500))
      return
    }

    const stdout = []
    let stdoutBytes = 0
    let stdoutOverflow = false
    const stderr = []
    let stderrBytes = 0
    let settled = false
    const finish = (error, result) => {
      if (settled) return
      settled = true
      if (error) reject(error)
      else resolve(result)
    }
    child.stdout.on('data', (chunk) => {
      if (stdoutOverflow) return
      stdoutBytes += chunk.length
      if (stdoutBytes > 64 * 1024 * 1024) {
        stdoutOverflow = true
        stdout.length = 0
        try { child.kill() } catch {}
        return
      }
      stdout.push(chunk)
    })
    child.stderr.on('data', (chunk) => {
      if (stderrBytes >= 8192) return
      const keep = chunk.length > 8192 - stderrBytes ? chunk.subarray(0, 8192 - stderrBytes) : chunk
      stderr.push(keep)
      stderrBytes += keep.length
    })
    child.on('error', (error) => {
      if (error && error.code === 'ENOENT') {
        finish(failure('spawn-failed', 'The native screenshot helper overlay.exe is missing or could not be started.', 500))
        return
      }
      finish(failure('capture-failed', error instanceof Error ? error.message : 'The native screenshot helper failed to start.', 500))
    })
    child.on('close', (code, signal) => {
      if (stdoutOverflow) {
        finish(failure('capture-failed', 'The screenshot helper returned an unexpectedly large image.', 500))
        return
      }
      finish(null, {
        code,
        signal,
        stdout: Buffer.concat(stdout),
        stderr: Buffer.concat(stderr).toString('utf8'),
      })
    })
    child.stdin.on('error', () => {})
    try {
      child.stdin.end(Buffer.from(JSON.stringify(payload), 'utf8'))
    } catch {
      // The child's 'error' or 'close' handler reports startup failures.
    }
  })
}

async function selectRegion({ hideWindow, labels }) {
  if (process.platform !== 'win32') {
    throw failure('unsupported-platform', 'Screen capture is supported only on Windows', 501)
  }
  if (!existsSync(HELPER)) {
    throw failure('spawn-failed', 'The native screenshot helper overlay.exe is missing.', 500)
  }

  const run = await runOverlay({ hideWindow, labels })
  const diagnostics = readHelperDiagnostics(run.stderr)
  if (run.code !== 0 || run.signal) {
    const how = run.signal ? `signal ${run.signal}` : `exit code ${run.code === null ? 'unknown' : run.code}`
    const detail = diagnostics.detail || (diagnostics.clipboardFailed ? diagnostics.clipboardError : '')
    throw failure('capture-failed', detail || `The screenshot helper failed (${how}).`, 500)
  }
  if (run.stdout.length === 0) {
    return { cancelled: true }
  }
  const { width, height } = pngSize(run.stdout)
  return {
    cancelled: false,
    image: `data:image/png;base64,${run.stdout.toString('base64')}`,
    width,
    height,
    clipboardCopied: !diagnostics.clipboardFailed,
  }
}

function readJsonBody(req, limit = 64 * 1024) {
  return new Promise((resolve, reject) => {
    const chunks = []
    let size = 0
    let failed = false
    req.on('data', (chunk) => {
      if (failed) return
      size += chunk.length
      if (size > limit) {
        failed = true
        reject(failure('bad-request', 'Request body too large', 400))
        req.resume()
        return
      }
      chunks.push(chunk)
    })
    req.on('end', () => {
      if (failed) return
      const text = Buffer.concat(chunks).toString('utf8').trim()
      if (text === '') { resolve({}); return }
      try {
        const value = JSON.parse(text)
        if (value === null || typeof value !== 'object' || Array.isArray(value)) {
          reject(failure('bad-request', 'Invalid request body', 400))
          return
        }
        resolve(value)
      } catch {
        reject(failure('bad-request', 'Invalid request body', 400))
      }
    })
    req.on('error', (error) => {
      if (!failed) { failed = true; reject(error) }
    })
  })
}

function sendJson(res, status, payload) {
  if (res.writableEnded || res.destroyed) return
  const body = Buffer.from(JSON.stringify(payload), 'utf8')
  res.writeHead(status, {
    'content-type': 'application/json; charset=utf-8',
    'content-length': String(body.length),
    'cache-control': 'no-store',
    'x-content-type-options': 'nosniff',
  })
  res.end(body)
}

async function handleCapture(req, res) {
  if (req.method !== 'POST') {
    res.setHeader('Allow', 'POST')
    sendJson(res, 405, { ok: false, code: 'method-not-allowed', error: 'Use POST' })
    return
  }
  if (req.headers['x-dsh-screenshot'] !== '1') {
    sendJson(res, 400, { ok: false, code: 'bad-request', error: 'Missing screenshot request header' })
    return
  }
  let options
  try {
    options = await readJsonBody(req)
  } catch (error) {
    sendJson(res, 400, {
      ok: false,
      code: 'bad-request',
      error: error instanceof Error ? error.message : 'Invalid request body',
    })
    return
  }
  if (selectionOpen) {
    sendJson(res, 409, { ok: false, code: 'busy', error: 'A screenshot selection is already open.' })
    return
  }

  selectionOpen = true
  try {
    const shot = await selectRegion({
      hideWindow: options.hideWindow === true,
      labels: cleanLabels(options.labels),
    })
    sendJson(res, 200, shot.cancelled
      ? { ok: true, cancelled: true }
      : {
          ok: true,
          cancelled: false,
          image: shot.image,
          width: shot.width,
          height: shot.height,
          clipboardCopied: shot.clipboardCopied,
        })
  } catch (error) {
    const code = error && typeof error.code === 'string' ? error.code : 'capture-failed'
    const status = error && Number.isInteger(error.status) ? error.status : 500
    const message = error instanceof Error ? error.message : 'Screen capture failed'
    sendJson(res, status, { ok: false, code, error: message })
  } finally {
    selectionOpen = false
  }
}

export function apply(ctx) {
  ctx.effect(() => ctx.webServer.register({
    kind: 'exact',
    path: ROUTE,
    handler: handleCapture,
  }), 'dsh-screenshot: capture route')
}
