import { flushPromises, mount } from '@vue/test-utils'
import type { VueWrapper } from '@vue/test-utils'
import { computed, defineComponent, h, onMounted, ref, watch } from 'vue'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import TemplateEditor from 'src/pages/sourceManager/templateManager/templateEditor.vue'

const { toBlob, upsertEmailTemplate, uploadToStaticFile, notifyError, notifySuccess, logError } = vi.hoisted(() => ({
  toBlob: vi.fn(),
  upsertEmailTemplate: vi.fn(),
  uploadToStaticFile: vi.fn(),
  notifyError: vi.fn(),
  notifySuccess: vi.fn(),
  logError: vi.fn()
}))

vi.mock('html-to-image', () => ({ toBlob }))
vi.mock('@tinymce/tinymce-vue', () => ({
  default: {
    props: ['init'],
    setup(props: { init: { setup: (instance: typeof editor) => void } }) {
      props.init.setup(editor)
      return () => h('div')
    }
  }
}))
vi.mock('loglevel', () => ({ default: { error: logError, debug: vi.fn() } }))
vi.mock('src/api/emailTemplate', () => ({ upsertEmailTemplate, getEmailTemplateById: vi.fn() }))
vi.mock('src/api/file', () => ({ uploadToStaticFile }))
vi.mock('src/config', () => ({ useConfig: () => ({ baseUrl: 'https://api.example.test', api: '/api/v1' }) }))
vi.mock('src/stores/user', () => ({ useUserInfoStore: () => ({ token: 'test-token' }) }))
vi.mock('src/i18n/helpers', () => ({ translateTemplate: (key: string) => key, translateAI: (key: string) => key }))
vi.mock('src/layouts/components/tags/routeHistories', () => ({ removeHistory: vi.fn() }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ locale: ref('zh-CN') }) }))
vi.mock('src/utils/dialog', () => ({
  notifyError,
  notifySuccess,
  notifyUntil: (task: () => Promise<void>) => task()
}))
vi.mock('src/pages/sourceManager/templateManager/useTinyMceAICopilot', () => ({
  useTinyMceAICopilot: () => ({
    copilotRunningTip: ref(''),
    onGenerateContentByCopilot: vi.fn(),
    onEnhanceContentByCopilot: vi.fn()
  })
}))

const editor = {
  getBody: vi.fn<() => HTMLElement | null>(),
  getContent: vi.fn<() => string>(),
  setContent: vi.fn<(content: string) => void>(),
  undoManager: { transact: vi.fn<(change: () => void) => void>() },
  ui: { registry: { addButton: vi.fn(), addMenuItem: vi.fn() } }
}

const ButtonStub = defineComponent({
  props: { icon: String },
  emits: ['click'],
  setup(props, { emit, slots }) {
    return () => h('button', { 'data-icon': props.icon, onClick: () => emit('click') }, slots.default?.())
  }
})

let body: HTMLElement
let wrapper: VueWrapper | undefined
const thumbnail = new Blob(['png'], { type: 'image/png' })

async function mountEditor(content: string) {
  body.innerHTML = content
  wrapper = mount(TemplateEditor, {
    props: { modelValue: '<p>Previous model value</p>' },
    global: { stubs: { QBtn: ButtonStub, AsyncTooltip: true } }
  })
  await wrapper.get('input').setValue('Template')
  return wrapper
}

beforeEach(() => {
  vi.clearAllMocks()
  vi.stubGlobal('computed', computed)
  vi.stubGlobal('onMounted', onMounted)
  vi.stubGlobal('ref', ref)
  vi.stubGlobal('watch', watch)
  vi.stubGlobal('useRoute', () => ({ query: {} }))
  vi.stubGlobal('useRouter', () => ({}))
  body = document.createElement('body')
  editor.getBody.mockImplementation(() => body)
  editor.getContent.mockImplementation(() => body.innerHTML)
  editor.setContent.mockImplementation((content) => {
    body.innerHTML = content
  })
  editor.undoManager.transact.mockImplementation((change) => change())
  toBlob.mockResolvedValue(thumbnail)
  upsertEmailTemplate.mockResolvedValue({ data: { id: 7 } })
  uploadToStaticFile.mockResolvedValue({})
})

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  vi.unstubAllGlobals()
})

it('cleans the editor, model and saved content before generating a thumbnail', async () => {
  const editorWrapper = await mountEditor('<p title="a\u001eb">马来西亚\u001e香港 😀 {{teachername}}</p>')
  const cleaned = '<p title="ab">马来西亚香港 😀 {{teachername}}</p>'
  let screenshotContent = ''
  toBlob.mockImplementation((node: HTMLElement) => {
    screenshotContent = node.innerHTML
    return Promise.resolve(thumbnail)
  })

  await editorWrapper.get('[data-icon="save"]').trigger('click')
  await flushPromises()

  expect(editor.undoManager.transact).toHaveBeenCalledOnce()
  expect(editor.setContent).toHaveBeenCalledWith(cleaned)
  expect(editorWrapper.emitted('update:modelValue')?.at(-1)).toEqual([cleaned])
  expect(screenshotContent).toBe(cleaned)
  expect(upsertEmailTemplate).toHaveBeenCalledWith({ id: 0, name: 'Template', content: cleaned })
  expect(uploadToStaticFile).toHaveBeenCalledWith('template-thumbnails', '7.png', thumbnail)
  expect(notifyError).not.toHaveBeenCalled()
  expect(notifySuccess).toHaveBeenCalledWith('saveTemplateSuccess')
})

it.each(['&#30;', '&#x1e;'])('cleans decoded character references before saving %s', async (reference) => {
  const editorWrapper = await mountEditor(`<p title="a${reference}b">中${reference}文😀</p>`)

  await editorWrapper.get('[data-icon="save"]').trigger('click')
  await flushPromises()

  expect(body.innerHTML).toBe('<p title="ab">中文😀</p>')
  expect(upsertEmailTemplate).toHaveBeenCalledWith({ id: 0, name: 'Template', content: body.innerHTML })
})

it('saves the latest valid editor content without resetting the editor', async () => {
  const content = '<p>中文 😀 {{name}} &amp; test</p>'
  const editorWrapper = await mountEditor(content)

  await editorWrapper.get('[data-icon="save"]').trigger('click')
  await flushPromises()

  expect(editor.setContent).not.toHaveBeenCalled()
  expect(editor.undoManager.transact).not.toHaveBeenCalled()
  expect(upsertEmailTemplate).toHaveBeenCalledWith({ id: 0, name: 'Template', content })
  expect(toBlob).toHaveBeenCalledWith(
    body,
    expect.objectContaining({
      backgroundColor: 'white',
      skipFonts: true,
      width: 600,
      height: 600
    })
  )
})

it('saves the cleaned snapshot when the model changes during thumbnail generation', async () => {
  let finishThumbnail: (blob: Blob) => void = () => {
    throw new Error('Thumbnail generation has not started')
  }
  toBlob.mockReturnValue(
    new Promise<Blob>((resolve) => {
      finishThumbnail = resolve
    })
  )
  const editorWrapper = await mountEditor('<p>Original\u001e</p>')

  await editorWrapper.get('[data-icon="save"]').trigger('click')
  await editorWrapper.setProps({ modelValue: '<p>Later edit</p>' })
  finishThumbnail(thumbnail)
  await flushPromises()

  expect(upsertEmailTemplate).toHaveBeenCalledWith({ id: 0, name: 'Template', content: '<p>Original</p>' })
})

it('reports thumbnail errors and still saves the cleaned template content', async () => {
  const error = new Error('Image load failed')
  toBlob.mockRejectedValue(error)
  const editorWrapper = await mountEditor('<p>Text\u001e</p>')

  await editorWrapper.get('[data-icon="save"]').trigger('click')
  await flushPromises()

  expect(logError).toHaveBeenCalledWith('[templateEditor] 生成缩略图失败: %O', error)
  expect(notifyError).toHaveBeenCalledWith('saveFailedCurrentContentStructureInvalid')
  expect(upsertEmailTemplate).toHaveBeenCalledWith({ id: 0, name: 'Template', content: '<p>Text</p>' })
  expect(uploadToStaticFile).not.toHaveBeenCalled()
})

it('rejects saving while the editor body is unavailable', async () => {
  const editorWrapper = await mountEditor('<p>Text</p>')
  editor.getBody.mockReturnValue(null)

  await editorWrapper.get('[data-icon="save"]').trigger('click')
  await flushPromises()

  expect(notifyError).toHaveBeenCalledWith('saveFailedCannotGenerateThumbnail')
  expect(toBlob).not.toHaveBeenCalled()
  expect(upsertEmailTemplate).not.toHaveBeenCalled()
})
