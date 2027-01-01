// Builds the site into website/dist, one page per language.
//
//   node website/build.mjs
//
// The download links point at the newest packages on GitHub Releases, so the
// site has to be rebuilt after a release. The Pages workflow does that.
import { cp, mkdir, readFile, rm, writeFile } from 'node:fs/promises'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = dirname(fileURLToPath(import.meta.url))
const readJson = async path => JSON.parse((await readFile(path, 'utf8')).replace(/^\uFEFF/, ''))
const escape = text => text.replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c])

const config = await readJson(join(root, 'config.json'))
const template = await readFile(join(root, 'src/index.html'), 'utf8')

async function newestPackages() {
  const headers = { 'User-Agent': 'GoodbyeAhmet-website' }
  if (process.env.GITHUB_TOKEN) headers.Authorization = `Bearer ${process.env.GITHUB_TOKEN}`
  const response = await fetch(`https://api.github.com/repos/${config.repository}/releases?per_page=30`, { headers })
  if (!response.ok) throw new Error(`GitHub answered ${response.status}.`)
  const assets = (await response.json()).filter(r => !r.draft && !r.prerelease).flatMap(r => r.assets)

  const newest = pattern => {
    const found = assets
      .map(a => ({ version: a.name.match(new RegExp(pattern))?.[1], url: a.browser_download_url, bytes: a.size }))
      .filter(a => a.version)
      .sort((a, b) => b.version.localeCompare(a.version, 'en', { numeric: true }))[0]
    if (!found) throw new Error(`No release matches ${pattern}.`)
    return found
  }
  return { windows: newest(config.windowsPackage), android: newest(config.androidPackage) }
}

const { windows, android } = await newestPackages()
const pathOf = language => (language.path === config.defaultLanguage ? '' : `${language.path}/`)
const reference = await readJson(join(root, `locales/${config.defaultLanguage}.json`))

const dist = join(root, 'dist')
await rm(dist, { recursive: true, force: true })
await cp(join(root, 'src'), dist, { recursive: true, filter: path => !path.endsWith('index.html') })

for (const language of config.languages) {
  const texts = await readJson(join(root, `locales/${language.path}.json`))
  const missing = Object.keys(reference).filter(key => !(key in texts))
  if (missing.length) throw new Error(`${language.path} lacks ${missing.join(', ')}.`)

  // Names of buttons and settings come from the apps, so the two cannot drift apart.
  const windowsApp = await readJson(join(root, `../GoodbyeAhmetWPF/local/${language.app}.json`))
  const androidApp = await readJson(join(root, `../GoodbyeAhmet.Mobile/Resources/Raw/${language.app}.json`))
  const names = {
    findBest: windowsApp.FindProfile,
    onlyListed: windowsApp.TargetedMode,
    skipVpn: androidApp.ExcludedApps,
  }
  const base = pathOf(language) ? '../' : './'
  const number = new Intl.NumberFormat(language.app, { maximumFractionDigits: 0 })
  const megabytes = bytes => `${number.format(bytes / 1e6)} MB`

  const values = {
    ...Object.fromEntries(Object.entries(texts).map(([key, text]) => [
      key,
      escape(text).replace(/\{(\w+)\}/g, (_, name) => {
        if (!(name in names)) throw new Error(`${language.path}: unknown name {${name}}.`)
        return `<b>${escape(names[name])}</b>`
      }),
    ])),
    lang: language.app,
    languageName: language.name,
    base,
    canonical: `https://${config.domain}/${pathOf(language)}`,
    origin: `https://${config.domain}`,
    repository: `https://github.com/${config.repository}`,
    connected: escape(windowsApp.Connected),
    disconnected: escape(windowsApp.Disconnected),
    toggle: escape(windowsApp.ToggleConnection),
    windowsUrl: windows.url,
    windowsVersion: windows.version,
    windowsSize: megabytes(windows.bytes),
    androidUrl: android.url,
    androidVersion: android.version,
    androidSize: megabytes(android.bytes),
    alternates: config.languages
      .map(l => `<link rel="alternate" hreflang="${l.path}" href="https://${config.domain}/${pathOf(l)}">`)
      .concat(`<link rel="alternate" hreflang="x-default" href="https://${config.domain}/en/">`)
      .join('\n  '),
    languageLinks: config.languages
      .map(l => `<li><a href="${base}${pathOf(l) || './'}" lang="${l.app}" hreflang="${l.path}" data-language="${l.path}"${l === language ? ' aria-current="page"' : ''}>${l.name}</a></li>`)
      .join('\n          '),
  }
  const html = template.replace(/\{\{(\w+)\}\}/g, (_, key) => {
    if (!(key in values)) throw new Error(`${language.path}: unknown text {{${key}}}.`)
    return values[key]
  })
  await mkdir(join(dist, pathOf(language)), { recursive: true })
  await writeFile(join(dist, pathOf(language), 'index.html'), html)
}

console.log(`Built ${config.languages.length} languages: Windows ${windows.version}, Android ${android.version}.`)
