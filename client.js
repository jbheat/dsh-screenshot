/* eslint-disable */
/**
 * Screenshot to chat — Client module.
 *
 * Adds a scissors button to the composer toolbar. Clicking it asks the Host to
 * run the native capture helper, which freezes the desktop and presents its
 * own borderless selection window. While that window is open the Harness
 * renderer is merely in the background: it is never resized, switched to full
 * screen, or covered by a second copy of the desktop. After selecting, the
 * user can draw shapes (rectangle, ellipse, line, arrow, pen) with a colour
 * and thickness, undo/redo, clear or reselect; the helper bakes those shapes
 * into the confirmed crop. When it returns the already-cropped PNG (which the
 * helper also copied to the Windows clipboard), the client hands it to the
 * composer through its ordinary paste intake so it becomes a regular draft
 * image attachment.
 */
window.__ModuleLoader__.load({
  id: '@local/dsh-screenshot',
  factory(require) {
    const React = require('react')
    const { useCallback, useEffect, useRef, useState } = React
    const h = React.createElement

    const NS = 'dsh-screenshot'
    const CAPTURE_API = 'api/dsh-screenshot/capture'

    const zh = {
      button: '截图到对话（框选屏幕区域并添加形状标注，添加到输入框并复制到剪贴板）',
      buttonHide: '截图到对话（截图时隐藏 DeepSeek Harness 窗口，框选并添加形状标注，添加到输入框并复制到剪贴板）',
      title: '截图到对话',
      hintDrag: '拖动框选要发送的区域 · 松开后可添加形状 · Esc 取消',
      hintAnnotate: '在选区内拖动添加形状 · Esc 取消',
      hintReady: '已选 {width} × {height} px',
      confirm: '添加到输入框',
      cancel: '取消',
      capturing: '正在打开截图框选…',
      options: '截图选项',
      hideWindow: '截图时隐藏 DeepSeek Harness 窗口',
      captureFailed: '截图失败：{message}',
      badResponse: '截图服务返回了异常响应（HTTP {status}）。',
      errUnsupported: '当前仅支持 Windows 桌面版截图。',
      errSpawn: '无法启动系统截图组件，请重试。',
      errBusy: '已有一个截图框选正在进行，请先完成或取消它。',
      decodeFailed: '无法读取截取的图片，请重试。',
      addFailed: '未能添加到输入框。请等当前回复完成或输入框恢复可编辑后再试。',
      clipboardFailed: '截图已添加到输入框，但未能写入系统剪贴板。请检查剪贴板是否被其他程序占用后重试。',
      toolRect: '矩形',
      toolEllipse: '椭圆',
      toolLine: '直线',
      toolArrow: '箭头',
      toolPen: '画笔',
      undo: '撤销 (Ctrl+Z)',
      redo: '重做 (Ctrl+Y)',
      clearShapes: '清空形状',
      reselect: '重新框选',
      strokeWidth: '粗细',
    }

    const en = {
      button: 'Screenshot to chat (select a region, add shapes, then add it to the composer and copy it to the clipboard)',
      buttonHide: 'Screenshot to chat (hide DeepSeek Harness, select a region, add shapes, then add it to the composer and copy it to the clipboard)',
      title: 'Screenshot to chat',
      hintDrag: 'Drag to select a region, then add shapes · Esc cancels',
      hintAnnotate: 'Drag inside the selection to add shapes · Esc cancels',
      hintReady: 'Selected {width} × {height} px',
      confirm: 'Add to composer',
      cancel: 'Cancel',
      capturing: 'Opening the screenshot selector…',
      options: 'Screenshot options',
      hideWindow: 'Hide DeepSeek Harness while capturing',
      captureFailed: 'Screenshot failed: {message}',
      badResponse: 'The screenshot service returned an unexpected response (HTTP {status}).',
      errUnsupported: 'Screen capture is available only in the Windows desktop app.',
      errSpawn: 'The native screenshot helper could not be started. Please try again.',
      errBusy: 'Another screenshot selection is already open. Finish or cancel it first.',
      decodeFailed: 'The captured image could not be read. Please try again.',
      addFailed: 'Could not add the screenshot to the composer. Wait for the current reply to finish or for the composer to become editable, then try again.',
      clipboardFailed: 'The screenshot was added to the composer, but it could not be copied to the system clipboard. Check whether another app is using the clipboard and try again.',
      toolRect: 'Rectangle',
      toolEllipse: 'Ellipse',
      toolLine: 'Line',
      toolArrow: 'Arrow',
      toolPen: 'Pen',
      undo: 'Undo (Ctrl+Z)',
      redo: 'Redo (Ctrl+Y)',
      clearShapes: 'Clear shapes',
      reselect: 'Reselect',
      strokeWidth: 'Width',
    }

    const CSS = `
.dsh-shot-trigger {
  display: grid;
  place-items: center;
  flex: none;
  width: 32px;
  height: 32px;
  padding: 0;
  border: none;
  border-radius: 999px;
  background: var(--dsw-specific-selector, var(--dsw-alias-bg-layer-2, #f3f5f8));
  color: var(--dsw-alias-label-primary, #1f2329);
  cursor: pointer;
}
@media (hover: hover) {
  .dsh-shot-trigger:hover:not(:disabled) {
    background: var(--dsw-alias-interactive-bg-hover-solid, rgba(0, 0, 0, 0.08));
  }
}
.dsh-shot-trigger:active:not(:disabled) { transform: scale(0.96); }
.dsh-shot-trigger:disabled { opacity: 0.5; cursor: default; }
.dsh-shot-trigger:focus-visible {
  outline: 2px solid var(--dsw-alias-brand-primary, #3f7cff);
  outline-offset: 2px;
}
.dsh-shot-control {
  position: relative;
  display: inline-flex;
  align-items: center;
  gap: 2px;
  flex: none;
}
.dsh-shot-more {
  position: relative;
  display: grid;
  place-items: center;
  flex: none;
  width: 20px;
  height: 28px;
  padding: 0;
  border: none;
  border-radius: 8px;
  background: transparent;
  color: var(--dsw-alias-label-secondary, #6b7280);
  cursor: pointer;
}
@media (hover: hover) {
  .dsh-shot-more:hover {
    background: var(--dsw-alias-interactive-bg-hover-solid, rgba(0, 0, 0, 0.08));
  }
}
.dsh-shot-more:active { transform: scale(0.95); }
.dsh-shot-more:focus-visible {
  outline: 2px solid var(--dsw-alias-brand-primary, #3f7cff);
  outline-offset: 2px;
}
.dsh-shot-more-on { color: var(--dsw-alias-label-primary, #1f2329); }
.dsh-shot-more-dot {
  position: absolute;
  top: 4px;
  right: 2px;
  width: 5px;
  height: 5px;
  border-radius: 50%;
  background: var(--dsw-alias-button-info-fill, #3f7cff);
}
.dsh-shot-spin { animation: dsh-shot-rotate 0.9s linear infinite; }
@keyframes dsh-shot-rotate { to { transform: rotate(360deg); } }
.dsh-shot-toast,
.dsh-shot-toast *,
.dsh-shot-menu,
.dsh-shot-menu * { box-sizing: border-box; }
.dsh-shot-toast {
  position: fixed;
  left: 50%;
  bottom: 104px;
  z-index: 2147483001;
  display: flex;
  align-items: center;
  gap: 9px;
  max-width: min(560px, 86vw);
  padding: 10px 14px;
  border: 1px solid var(--dsw-alias-border-l2, #dfe3ea);
  border-radius: 10px;
  background: var(--dsw-alias-bg-overlay, #ffffff);
  box-shadow: 0 12px 32px rgba(0, 0, 0, 0.28);
  color: var(--dsw-alias-label-primary, #1f2329);
  font-size: 13px;
  line-height: 20px;
  transform: translateX(-50%);
}
.dsh-shot-toast-mark {
  display: grid;
  place-items: center;
  flex: none;
  width: 18px;
  height: 18px;
  border-radius: 50%;
  background: var(--dsw-alias-state-error-primary, #d33a3f);
  color: #ffffff;
  font-size: 12px;
  font-weight: 700;
  line-height: 18px;
}
.dsh-shot-toast-text { min-width: 0; overflow-wrap: anywhere; }
.dsh-shot-menu {
  position: fixed;
  z-index: 2147483002;
  width: max-content;
  max-width: calc(100vw - 24px);
  padding: 2px;
  border: 1px solid var(--dsw-alias-border-l2, #dfe3ea);
  border-radius: 8px;
  background: var(--dsw-alias-bg-overlay, #ffffff);
  box-shadow: 0 8px 24px rgba(0, 0, 0, 0.24);
  color: var(--dsw-alias-label-primary, #1f2329);
  font-family: inherit;
  font-size: 13px;
  line-height: 20px;
  user-select: none;
  -webkit-user-select: none;
}
.dsh-shot-menu-item {
  display: flex;
  align-items: center;
  gap: 5px;
  width: 100%;
  padding: 3px 7px 3px 4px;
  border: none;
  border-radius: 5px;
  background: transparent;
  color: inherit;
  font: inherit;
  text-align: left;
  cursor: pointer;
}
@media (hover: hover) {
  .dsh-shot-menu-item:hover {
    background: var(--dsw-alias-interactive-bg-hover-solid, rgba(0, 0, 0, 0.06));
  }
}
.dsh-shot-menu-item:focus-visible {
  outline: 2px solid var(--dsw-alias-brand-primary, #3f7cff);
  outline-offset: -2px;
}
.dsh-shot-check {
  display: grid;
  place-items: center;
  flex: none;
  width: 16px;
  height: 16px;
  border: 1.5px solid var(--dsw-alias-border-l2, #cfd5df);
  border-radius: 4px;
  background: transparent;
  color: var(--dsw-alias-label-on-color, #ffffff);
}
.dsh-shot-check-on {
  border-color: var(--dsw-alias-button-info-fill, #3f7cff);
  background: var(--dsw-alias-button-info-fill, #3f7cff);
}
.dsh-shot-menu-label {
  color: var(--dsw-alias-label-primary, #1f2329);
  font-weight: 500;
}
@media (prefers-reduced-motion: reduce) {
  .dsh-shot-spin { animation: none; }
  .dsh-shot-trigger:active:not(:disabled) { transform: none; }
}
`

    function screenshotFileName(date) {
      const pad = (value) => String(value).padStart(2, '0')
      return `screenshot-${date.getFullYear()}${pad(date.getMonth() + 1)}${pad(date.getDate())}-${pad(date.getHours())}${pad(date.getMinutes())}${pad(date.getSeconds())}.png`
    }

    function waitForAttachment(countRef, before, attempts, intervalMs) {
      return new Promise((resolve) => {
        let remaining = attempts
        const check = () => {
          if (countRef.current > before) {
            resolve(true)
            return
          }
          remaining -= 1
          if (remaining <= 0) {
            resolve(false)
            return
          }
          setTimeout(check, intervalMs)
        }
        setTimeout(check, intervalMs)
      })
    }

    const HIDE_PREF_KEY = 'dsh-screenshot-hide-window'

    function readHidePreference() {
      try { return localStorage.getItem(HIDE_PREF_KEY) === '1' } catch (_error) { return false }
    }

    function writeHidePreference(value) {
      try { localStorage.setItem(HIDE_PREF_KEY, value ? '1' : '0') } catch (_error) {}
    }

    function captureErrorText(t, payload, status) {
      const code = payload && typeof payload.code === 'string' ? payload.code : ''
      if (code === 'unsupported-platform') return t('errUnsupported')
      if (code === 'spawn-failed') return t('errSpawn')
      if (code === 'busy') return t('errBusy')
      if (code === 'capture-failed' && payload && typeof payload.error === 'string' && payload.error) {
        return t('captureFailed', { message: payload.error })
      }
      return t('badResponse', { status })
    }

    function overlayLabels(t) {
      return {
        title: t('title'),
        hintDrag: t('hintDrag'),
        hintAnnotate: t('hintAnnotate'),
        hintReady: t('hintReady'),
        cancel: t('cancel'),
        confirm: t('confirm'),
        toolRect: t('toolRect'),
        toolEllipse: t('toolEllipse'),
        toolLine: t('toolLine'),
        toolArrow: t('toolArrow'),
        toolPen: t('toolPen'),
        undo: t('undo'),
        redo: t('redo'),
        clearShapes: t('clearShapes'),
        reselect: t('reselect'),
        strokeWidth: t('strokeWidth'),
      }
    }

    function ScissorsIcon({ size = 18 }) {
      return h('svg', {
        viewBox: '0 0 24 24', width: size, height: size, fill: 'none', stroke: 'currentColor',
        strokeWidth: 1.7, strokeLinecap: 'round', strokeLinejoin: 'round', 'aria-hidden': true, focusable: 'false',
      },
      h('circle', { cx: 6.5, cy: 7, r: 2.6 }),
      h('circle', { cx: 6.5, cy: 17, r: 2.6 }),
      h('path', { d: 'M8.65 8.35 20 17.5' }),
      h('path', { d: 'M8.65 15.65 20 6.5' }),
      h('path', { d: 'M12.2 12h.01' }))
    }

    function SpinnerIcon({ size = 16 }) {
      return h('svg', {
        viewBox: '0 0 16 16', width: size, height: size, className: 'dsh-shot-spin', 'aria-hidden': true, focusable: 'false',
      },
      h('circle', { cx: 8, cy: 8, r: 6, fill: 'none', stroke: 'currentColor', strokeOpacity: 0.25, strokeWidth: 2 }),
      h('path', { d: 'M8 2a6 6 0 0 1 6 6', fill: 'none', stroke: 'currentColor', strokeWidth: 2, strokeLinecap: 'round' }))
    }

    function CheckIcon({ size = 14 }) {
      return h('svg', {
        viewBox: '0 0 16 16', width: size, height: size, fill: 'none', stroke: 'currentColor',
        strokeWidth: 1.9, strokeLinecap: 'round', strokeLinejoin: 'round', 'aria-hidden': true, focusable: 'false',
      }, h('path', { d: 'M3.2 8.4 6.4 11.4 12.8 4.8' }))
    }

    function ChevronDownIcon({ size = 12 }) {
      return h('svg', {
        viewBox: '0 0 12 12', width: size, height: size, fill: 'none', stroke: 'currentColor',
        strokeWidth: 1.6, strokeLinecap: 'round', strokeLinejoin: 'round', 'aria-hidden': true, focusable: 'false',
      }, h('path', { d: 'M2.5 4.5 6 8l3.5-3.5' }))
    }

    function ScreenshotButton({ t, useDocumentPortal, useInput }) {
      const Portal = useDocumentPortal()
      const phase = useInput((state) => (state && state.phase) || 'plain')
      const attachmentCount = useInput((state) => (state && state.attachmentIds ? state.attachmentIds.length : 0))

      const [busy, setBusy] = useState(false)
      const [toast, setToast] = useState(null)
      const [hideOnCapture, setHideOnCapture] = useState(readHidePreference)
      const [menuOpen, setMenuOpen] = useState(false)
      const [menuPos, setMenuPos] = useState({ right: 12, bottom: 12 })

      const triggerRef = useRef(null)
      const controlRef = useRef(null)
      const moreRef = useRef(null)
      const menuRef = useRef(null)
      const menuItemRef = useRef(null)
      const abortRef = useRef(null)
      const previousFocusRef = useRef(null)
      const clickFocusRef = useRef(null)
      const busyRef = useRef(false)
      const countRef = useRef(attachmentCount)

      countRef.current = attachmentCount

      const restoreFocus = useCallback(() => {
        const previous = previousFocusRef.current
        previousFocusRef.current = null
        setTimeout(() => {
          try {
            if (previous && previous.isConnected && typeof previous.focus === 'function') {
              previous.focus({ preventScroll: true })
            } else if (triggerRef.current) {
              triggerRef.current.focus({ preventScroll: true })
            }
          } catch (_error) {}
        }, 0)
      }, [])

      useEffect(() => {
        return () => {
          if (abortRef.current) abortRef.current.abort()
        }
      }, [])

      useEffect(() => {
        if (!toast) return undefined
        const timer = setTimeout(() => setToast(null), 6000)
        return () => clearTimeout(timer)
      }, [toast])

      useEffect(() => {
        if (!menuOpen) return undefined
        const onPointerDown = (event) => {
          const target = event.target
          if (target instanceof Node && (menuRef.current?.contains(target) || controlRef.current?.contains(target))) return
          setMenuOpen(false)
        }
        const onKeyDown = (event) => {
          if (event.key !== 'Escape') return
          event.preventDefault()
          event.stopPropagation()
          setMenuOpen(false)
          try { moreRef.current?.focus({ preventScroll: true }) } catch (_error) {}
        }
        document.addEventListener('pointerdown', onPointerDown, true)
        document.addEventListener('keydown', onKeyDown, true)
        const timer = setTimeout(() => {
          try { menuItemRef.current?.focus({ preventScroll: true }) } catch (_error) {}
        }, 0)
        return () => {
          document.removeEventListener('pointerdown', onPointerDown, true)
          document.removeEventListener('keydown', onKeyDown, true)
          clearTimeout(timer)
        }
      }, [menuOpen])

      const toggleMenu = useCallback(() => {
        if (menuOpen) {
          setMenuOpen(false)
          return
        }
        const more = moreRef.current
        if (!more) return
        const rect = more.getBoundingClientRect()
        // Right-anchor the shrink-wrapped menu to the chevron so its width
        // follows the label instead of filling a fixed panel.
        const right = Math.max(12, window.innerWidth - rect.right)
        const bottom = Math.max(12, window.innerHeight - rect.top + 6)
        setMenuPos({ right, bottom })
        setMenuOpen(true)
      }, [menuOpen])

      const toggleHideOption = useCallback(() => {
        const next = !hideOnCapture
        writeHidePreference(next)
        setHideOnCapture(next)
      }, [hideOnCapture])

      const triggerCapture = useCallback(async () => {
        if (busyRef.current) return
        setMenuOpen(false)
        busyRef.current = true
        setBusy(true)
        setToast(null)
        const active = document.activeElement
        const beforeClick = clickFocusRef.current
        previousFocusRef.current = beforeClick instanceof HTMLElement && beforeClick.isConnected
          ? beforeClick
          : (active instanceof HTMLElement ? active : null)
        clickFocusRef.current = null
        const controller = new AbortController()
        abortRef.current = controller
        try {
          let response
          try {
            response = await fetch(CAPTURE_API, {
              method: 'POST',
              headers: { 'content-type': 'application/json', 'x-dsh-screenshot': '1' },
              body: JSON.stringify({ hideWindow: hideOnCapture, labels: overlayLabels(t) }),
              credentials: 'same-origin',
              cache: 'no-store',
              signal: controller.signal,
            })
          } catch (error) {
            if (error && error.name === 'AbortError') return
            throw new Error(t('captureFailed', { message: error instanceof Error ? error.message : String(error) }))
          }
          let payload = null
          try { payload = await response.json() } catch (_error) { payload = null }
          if (abortRef.current !== controller) return
          if (!response.ok || !payload || payload.ok !== true) {
            throw new Error(captureErrorText(t, payload, response.status))
          }
          if (payload.cancelled === true) return
          if (typeof payload.image !== 'string' || !payload.image.startsWith('data:image/png;base64,')) {
            throw new Error(t('decodeFailed'))
          }

          // The native helper already cropped the chosen rectangle. Turn that
          // PNG into a File without re-encoding it through a canvas.
          let blob
          try {
            const imageResponse = await fetch(payload.image)
            blob = await imageResponse.blob()
          } catch (_error) {
            throw new Error(t('decodeFailed'))
          }
          if (abortRef.current !== controller) return
          if (!blob || blob.size === 0) throw new Error(t('decodeFailed'))

          const previous = previousFocusRef.current
          if (previous && previous.isConnected && typeof previous.focus === 'function') {
            try { previous.focus({ preventScroll: true }) } catch (_error) {}
          }
          const file = new File([blob], screenshotFileName(new Date()), { type: 'image/png' })
          const before = countRef.current
          const data = new DataTransfer()
          data.items.add(file)
          // Use the composer's own document-level paste intake so the capture
          // enters the ordinary draft-attachment pipeline (preview, upload,
          // validation, removal and submission). Dispatch from the composer
          // element that had focus before the native selector opened.
          const paste = new ClipboardEvent('paste', { bubbles: true, cancelable: true, clipboardData: data })
          const dispatchTarget = previous && previous.isConnected ? previous : document.body
          dispatchTarget.dispatchEvent(paste)
          const accepted = await waitForAttachment(countRef, before, 30, 25)
          if (abortRef.current !== controller) return
          if (!accepted) {
            setToast({ message: t('addFailed') })
          } else if (payload.clipboardCopied === false) {
            setToast({ message: t('clipboardFailed') })
          }
        } catch (error) {
          if (error && error.name === 'AbortError') return
          setToast({ message: error instanceof Error ? error.message : String(error) })
        } finally {
          if (abortRef.current === controller) abortRef.current = null
          busyRef.current = false
          setBusy(false)
          restoreFocus()
        }
      }, [hideOnCapture, restoreFocus, t])

      const frozen = phase === 'submitting' || phase === 'sending'
      const triggerDisabled = busy || frozen

      const toastNode = toast ? h('div', {
        key: 'toast',
        className: 'dsh-shot-toast',
        role: 'alert',
      },
      h('span', { className: 'dsh-shot-toast-mark', 'aria-hidden': true }, '!'),
      h('span', { className: 'dsh-shot-toast-text' }, toast.message)) : null

      const menuNode = menuOpen && !busy ? h('div', {
        key: 'menu',
        ref: menuRef,
        className: 'dsh-shot-menu',
        style: { right: `${menuPos.right}px`, bottom: `${menuPos.bottom}px` },
        role: 'menu',
        'aria-label': t('options'),
      }, h('button', {
        ref: menuItemRef,
        type: 'button',
        className: 'dsh-shot-menu-item',
        role: 'menuitemcheckbox',
        'aria-checked': hideOnCapture,
        onClick: toggleHideOption,
      },
      h('span', {
        className: hideOnCapture ? 'dsh-shot-check dsh-shot-check-on' : 'dsh-shot-check',
        'aria-hidden': true,
      }, hideOnCapture ? h(CheckIcon, { size: 11 }) : null),
      h('span', { className: 'dsh-shot-menu-label' }, t('hideWindow')))) : null

      const portalChildren = []
      if (toastNode) portalChildren.push(toastNode)
      if (menuNode) portalChildren.push(menuNode)
      return h(React.Fragment, null,
        h('style', { 'data-dsh-screenshot-style': '' }, CSS),
        h('div', { ref: controlRef, className: 'dsh-shot-control' },
          h('button', {
            ref: triggerRef,
            type: 'button',
            className: 'dsh-shot-trigger',
            'aria-label': busy ? t('capturing') : hideOnCapture ? t('buttonHide') : t('button'),
            'aria-haspopup': 'dialog',
            'aria-busy': busy || undefined,
            title: busy ? t('capturing') : hideOnCapture ? t('buttonHide') : t('button'),
            disabled: triggerDisabled,
            onPointerDown: (event) => {
              if (event.button !== 0) return
              const focused = document.activeElement
              clickFocusRef.current = focused instanceof HTMLElement ? focused : null
            },
            onClick: () => { void triggerCapture() },
          }, busy ? h(SpinnerIcon, { size: 16 }) : h(ScissorsIcon, { size: 18 })),
          h('button', {
            ref: moreRef,
            type: 'button',
            className: hideOnCapture ? 'dsh-shot-more dsh-shot-more-on' : 'dsh-shot-more',
            'aria-label': t('options'),
            'aria-haspopup': 'menu',
            'aria-expanded': menuOpen,
            title: t('options'),
            disabled: busy,
            onClick: toggleMenu,
          }, h(ChevronDownIcon, { size: 12 }),
            hideOnCapture ? h('span', { className: 'dsh-shot-more-dot', 'aria-hidden': true }) : null)),
        portalChildren.length > 0 ? h(Portal, null, portalChildren) : null)
    }

    return {
      inject: ['slots', 'locale'],
      apply(ctx) {
        ctx.effect(() => ctx.locale.register(NS, {
          zh,
          en,
          ja: en,
          es: en,
          fr: en,
          de: en,
          ru: en,
          pt: en,
        }), 'dsh-screenshot: dictionaries')
        ctx.slots.inject('conversation.input.left', () => ctx.slots.register({
          name: 'conversation.input.left',
          id: 'dsh-screenshot',
          order: 100,
          locale: NS,
        }, ScreenshotButton))
      },
    }
  },
})
