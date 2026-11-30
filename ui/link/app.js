const SOURCE_KEY = 'stream-link'

const input = document.getElementById('stream-link')
const playButton = document.getElementById('play-button')
const status = document.getElementById('status')

playButton.addEventListener('click', playLink)
input.addEventListener('keydown', (event) => {
  if (event.key !== 'Enter') return
  event.preventDefault()
  playLink()
})

function syncVisualViewport() {
  const height = window.visualViewport?.height
  if (Number.isFinite(height) && height > 0)
    document.documentElement.style.setProperty('--streamlink-viewport-height', `${height}px`)
}

function keepInputVisible() {
  requestAnimationFrame(() => input.scrollIntoView({ block: 'nearest', inline: 'nearest' }))
}

input.addEventListener('focus', () => {
  syncVisualViewport()
  window.setTimeout(keepInputVisible, 120)
})

window.addEventListener('resize', syncVisualViewport)
window.visualViewport?.addEventListener('resize', () => {
  syncVisualViewport()
  if (document.activeElement === input) keepInputVisible()
})

syncVisualViewport()

function playLink() {
  const value = input.value.trim()
  let url

  try {
    url = new URL(value)
  } catch {
    showStatus('Enter a valid HTTPS URL.', true)
    input.focus()
    return
  }

  if (url.protocol !== 'https:' || url.username || url.password) {
    showStatus('Use an HTTPS link without embedded credentials.', true)
    input.focus()
    return
  }

  showStatus('Resolving link…')
  window.parent.postMessage({
    source: 'mediapager-plugin',
    type: 'play',
    sourceKey: SOURCE_KEY,
    externalId: url.href,
    title: displayName(url),
  }, '*')
}

function displayName(url) {
  if (/\bdailymotion\.com$|\bdai\.ly$/i.test(url.hostname)) {
    const videoId = url.pathname.match(/\/video\/([^/?]+)/i)?.[1]
    return videoId ? `Dailymotion · ${videoId}` : 'Dailymotion link'
  }
  const file = url.pathname.split('/').filter(Boolean).at(-1)
  if (!file) return url.hostname
  try { return decodeURIComponent(file).slice(0, 120) } catch { return file.slice(0, 120) }
}

function showStatus(message, isError = false) {
  status.textContent = message
  status.classList.toggle('error', isError)
}

window.parent.postMessage({ source: 'mediapager-plugin', type: 'ready' }, '*')
