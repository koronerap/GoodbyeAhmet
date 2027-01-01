const root = document.documentElement
const LANGUAGE_KEY = 'ga-lang'

// Phones get their own package first.
if (/Android/i.test(navigator.userAgent)) root.classList.add('android')

// The first visit to the home page goes to the visitor's language. After that
// the language they chose stays.
const links = [...document.querySelectorAll('[data-language]')]
function read(key) { try { return localStorage.getItem(key) } catch { return null } }
function save(key, value) { try { localStorage.setItem(key, value) } catch { /* private window */ } }
for (const link of links) link.addEventListener('click', () => save(LANGUAGE_KEY, link.dataset.language))

const current = links.find(link => link.hasAttribute('aria-current')).dataset.language
if (current === links[0].dataset.language && !location.hash) {
  const match = wanted => {
    const code = wanted.toLowerCase()
    if (code.startsWith('zh')) return /tw|hk|mo|hant/.test(code) ? 'zh-TW' : 'zh-CN'
    return links.find(link => link.dataset.language === code.split('-')[0])?.dataset.language
  }
  const target = match(read(LANGUAGE_KEY) ?? '') ?? navigator.languages.map(match).find(Boolean) ?? 'en'
  if (target !== current) location.replace(links.find(link => link.dataset.language === target).href)
}

const menu = document.querySelector('.languages')
document.addEventListener('click', event => { if (!menu.contains(event.target)) menu.open = false })
menu.addEventListener('keydown', event => {
  if (event.key !== 'Escape' || !menu.open) return
  menu.open = false
  menu.querySelector('summary').focus()
})

// The picture the apps draw: packets break against an inspection wall, and slip
// through in two halves once the button is on.
const PACKETS = {
  perPixel: 1 / 15000, least: 22, most: 64, height: 8, lane: 46,
  speed: [60, 130], length: [18, 46], onSpeed: 1.7, reach: 620,
  splitZone: 120, breakTime: .55, openRate: 2.2,
  idle: '#7c8cc4', blocked: '#ff7a5c', free: '#ffd27f', wall: '#55659c',
}
const opening = document.querySelector('.opening')
const canvas = document.querySelector('.packets')
const power = document.querySelector('.power')
const pen = canvas.getContext('2d')
const still = matchMedia('(prefers-reduced-motion: reduce)')
const between = ([low, high]) => low + Math.random() * (high - low)
const clamp = (value, low, high) => Math.min(Math.max(value, low), high)

let on = false, open = 0, width = 0, height = 0, top = 0, wall = 0, start = 0, lanes = [], quiet = [0, 0], packets = [], last = 0, frame = 0, visible = true

function respawn(packet, x) {
  return Object.assign(packet, {
    x, length: between(PACKETS.length), speed: between(PACKETS.speed), hit: -1,
    y: lanes[Math.floor(Math.random() * lanes.length)],
  })
}

function measure() {
  const box = opening.getBoundingClientRect(), button = power.getBoundingClientRect()
  const scale = Math.min(devicePixelRatio || 1, 2)
  width = box.width; height = box.height
  canvas.width = width * scale; canvas.height = height * scale
  pen.setTransform(scale, 0, 0, scale, 0, 0)
  wall = button.left + button.width / 2 - box.left
  const middle = button.top + button.height / 2 - box.top
  opening.style.setProperty('--x', `${wall}px`)
  opening.style.setProperty('--y', `${middle}px`)
  // The packets stay clear of the text: beside it on wide screens, below it on phones.
  const offer = document.querySelector('.offer').getBoundingClientRect()
  const beside = offer.right < button.left
  top = beside ? document.querySelector('.bar').offsetHeight : offer.bottom - box.top + 12
  start = beside ? Math.max(offer.right - box.left + 24, wall - PACKETS.reach) : 0
  // Nothing is drawn behind the words under the button.
  const words = document.querySelector('.state').getBoundingClientRect(), note = document.querySelector('.demo .note').getBoundingClientRect()
  quiet = [words.top - box.top - 4, note.bottom - box.top + 10]
  const laneCount = Math.max(1, Math.floor((height - top) / PACKETS.lane)), lane = (height - top) / laneCount
  lanes = Array.from({ length: laneCount }, (_, i) => top + (i + .5) * lane).filter(y => y < quiet[0] - 14 || y > quiet[1] + 14)
  const count = clamp(Math.round((width - start) * (height - top) * PACKETS.perPixel * 1.6), PACKETS.least, PACKETS.most)
  packets = Array.from({ length: count }, () => respawn({}, start + Math.random() * ((on ? width : wall) - start - PACKETS.length[1])))
  draw()
}

function step(seconds) {
  open = clamp(open + (on ? seconds : -seconds) * PACKETS.openRate, 0, 1)
  for (const p of packets) {
    if (p.hit >= 0) {
      p.hit += seconds
      if (p.hit > PACKETS.breakTime) respawn(p, start - Math.random() * 120)
      continue
    }
    const before = p.x + p.length
    p.x += p.speed * (on ? PACKETS.onSpeed : 1) * seconds
    if (!on && before <= wall && p.x + p.length > wall) { p.x = wall - p.length; p.hit = 0 }
    if (p.x > width + 10) respawn(p, start - Math.random() * 80)
  }
}

function pill(x, y, length) {
  if (length <= 0) return
  pen.beginPath()
  pen.roundRect(x, y - PACKETS.height / 2, length, PACKETS.height, PACKETS.height / 2)
  pen.fill()
}

function draw() {
  pen.clearRect(0, 0, width, height)
  const bars = Math.round((height - top) / 44), bar = (height - top) / bars
  pen.fillStyle = PACKETS.wall
  pen.globalAlpha = 1 - open * .75
  for (let i = 0; i < bars; i++) {
    const length = (bar - 8) * (1 - open * .7)
    if (top + (i + 1) * bar > quiet[0] && top + i * bar < quiet[1]) continue
    pen.beginPath()
    pen.roundRect(wall - 2, top + i * bar + (bar - length) / 2, 4, length, 2)
    pen.fill()
  }
  for (const p of packets) {
    if (p.hit >= 0) {
      const t = Math.min(p.hit / PACKETS.breakTime, 1), ease = 1 - (1 - t) ** 2
      pen.globalAlpha = 1 - t
      pen.fillStyle = PACKETS.blocked
      const squeezed = p.length * Math.max(0, 1 - t * 3)
      pill(wall - squeezed - 3, p.y, squeezed)
      for (const i of [-1, 0, 1]) {
        pen.beginPath()
        pen.arc(wall - 6 - ease * (30 - Math.abs(i) * 7), p.y + i * ease * 17, 2.4 - t * 1.2, 0, Math.PI * 2)
        pen.fill()
      }
      continue
    }
    const centre = p.x + p.length / 2
    pen.globalAlpha = clamp(Math.min((centre - start) / 110, (width - centre) / 50), 0, 1) * .95
    pen.fillStyle = on ? PACKETS.free : PACKETS.idle
    let split = open * Math.max(0, 1 - Math.abs(centre - wall) / PACKETS.splitZone)
    split = split * split * (3 - 2 * split)
    if (split < .02) { pill(p.x, p.y, p.length); continue }
    const half = p.length / 2
    pill(p.x - split * 6, p.y + split * 8, half - 1)
    pill(p.x + half + split * 6, p.y - split * 8, half - 1)
  }
  pen.globalAlpha = 1
}

function tick(now) {
  step(Math.min((now - last) / 1000, .05))
  last = now
  draw()
  frame = requestAnimationFrame(tick)
}

function run() {
  cancelAnimationFrame(frame)
  if (visible && !still.matches) { last = performance.now(); frame = requestAnimationFrame(tick) }
}

const state = document.querySelector('.state')
const [title, hint] = state.children
const off = [title.textContent, hint.textContent]
power.addEventListener('click', () => {
  on = !on
  opening.classList.toggle('on', on)
  power.setAttribute('aria-pressed', on)
  ;[title.textContent, hint.textContent] = on ? [state.dataset.on, state.dataset.onHint] : off
  if (still.matches) { open = on ? 1 : 0; measure() }
})

new IntersectionObserver(([entry]) => { visible = entry.isIntersecting; run() }).observe(opening)
new ResizeObserver(measure).observe(opening)
still.addEventListener('change', run)
