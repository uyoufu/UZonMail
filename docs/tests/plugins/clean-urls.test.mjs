import assert from 'node:assert/strict'
import { before, test } from 'node:test'
import { fileURLToPath } from 'node:url'
import { viteBundler } from '@vuepress/bundler-vite'
import { createBuildApp, createPage } from 'vuepress/core'

import { cleanUrlsPlugin } from '../../docs/.vuepress/plugins/clean-urls.ts'

let app

before(async () => {
  app = createBuildApp({
    source: fileURLToPath(new URL('../../docs/', import.meta.url)),
    pagePatterns: [],
    locales: { '/': { lang: 'zh-CN' }, '/en/': { lang: 'en-US' } },
    theme: { name: 'clean-urls-test-theme' },
    bundler: viteBundler(),
    plugins: [cleanUrlsPlugin()]
  })
  await app.init()
})

const routes = [
  ['guide/installation/docker.md', '/guide/installation/docker', 'guide/installation/docker.html'],
  ['en/guide/installation/docker.md', '/en/guide/installation/docker', 'en/guide/installation/docker.html'],
  ['index.md', '/', 'index.html'],
  ['README.md', '/', 'index.html'],
  ['guide/README.md', '/guide/', 'guide/index.html'],
  ['guide/index.md', '/guide/', 'guide/index.html'],
  ['en/index.md', '/en/', 'en/index.html'],
  ['en/guide/README.md', '/en/guide/', 'en/guide/index.html'],
  ['guide/v1.2.md', '/guide/v1.2', 'guide/v1.2.html'],
  ['guide/安装 指南.md', encodeURI('/guide/安装 指南'), 'guide/安装 指南.html']
]

for (const [file, expectedPath, expectedOutput] of routes) {
  test(`creates the route and output for ${file}`, async () => {
    const page = await createPage(app, {
      filePath: app.dir.source(file),
      content: '# Page'
    })

    assert.equal(page.path, expectedPath)
    assert.equal(page.data.path, expectedPath)
    assert.equal(page.htmlFilePathRelative, expectedOutput)
    assert.equal(page.pathLocale, file.startsWith('en/') ? '/en/' : '/')
  })
}

for (const permalink of ['/custom/address', '/custom/address.html']) {
  test(`honors the source permalink ${permalink}`, async () => {
    const page = await createPage(app, {
      filePath: app.dir.source('guide/custom.md'),
      content: `---\npermalink: ${permalink}\n---\n# Page`
    })

    assert.equal(page.path, permalink)
    assert.equal(page.data.path, permalink)
  })
}

test('honors a null source permalink', async () => {
  const page = await createPage(app, {
    filePath: app.dir.source('guide/default.md'),
    content: '---\npermalink: null\n---\n# Page'
  })

  assert.equal(page.path, '/guide/default.html')
  assert.equal(page.permalink, null)
})

test('honors programmatic frontmatter and path precedence', async () => {
  const page = await createPage(app, {
    filePath: app.dir.source('guide/custom.md'),
    content: '# Page',
    frontmatter: { permalink: '/custom/permalink' }
  })
  const explicitPathPage = await createPage(app, {
    filePath: app.dir.source('guide/custom.md'),
    content: '---\npermalink: /custom/permalink\n---\n# Page',
    path: '/custom/path.html'
  })

  assert.equal(page.path, '/custom/permalink')
  assert.equal(explicitPathPage.path, '/custom/path.html')
  assert.equal(explicitPathPage.data.path, '/custom/path.html')
})

test('supports generated pages and the conventional 404 route', async () => {
  const generated = await createPage(app, { path: '/generated.html', content: '# Page' })
  const notFound = await createPage(app, {
    filePath: app.dir.source('404.md'),
    content: '# Not found'
  })

  assert.equal(generated.path, '/generated.html')
  assert.equal(notFound.path, '/404.html')
  assert.equal(notFound.htmlFilePathRelative, '404.html')
  assert.ok(app.pages.some(page => page.path === '/404.html'))
})

test('prepares legacy redirects and Markdown links with query strings and anchors', async () => {
  const page = await createPage(app, {
    filePath: app.dir.source('guide/docker.md'),
    content: '# Docker\n[Install](./docker.md?mode=test#install)\n[Legacy](./docker.html#install)'
  })
  const files = new Map()
  const originalWriteTemp = app.writeTemp
  const originalPages = app.pages
  app.pages = [page]
  app.writeTemp = async (file, content) => {
    files.set(file, content)
    return app.dir.temp(file)
  }

  try {
    await app.prepare()
    const source = files.get('internal/routes.js')
    const { redirects, routes } = await import(`data:text/javascript,${encodeURIComponent(source)}`)

    assert.equal(redirects['/guide/docker.html'], '/guide/docker')
    assert.ok(routes['/guide/docker'])
    assert.match(page.contentRendered, /to="\/guide\/docker\.html\?mode=test#install"/)
    assert.match(page.contentRendered, /to="\/guide\/docker\.html#install"/)
  } finally {
    app.writeTemp = originalWriteTemp
    app.pages = originalPages
  }
})
