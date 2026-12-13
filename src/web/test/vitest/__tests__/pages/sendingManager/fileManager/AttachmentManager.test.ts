import { flushPromises, mount } from '@vue/test-utils'
import { computed, nextTick, onMounted, ref, shallowRef, watch } from 'vue'
import { afterAll, beforeAll, expect, it, vi } from 'vitest'
import AttachmentManager from 'src/pages/sendingManager/fileManager/AttachmentManager.vue'

vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('src/i18n/helpers', () => ({ t: (key: string) => key, translateButton: (key: string) => key }))
vi.mock('src/api/base/httpClient', () => ({ httpClient: {} }))
vi.mock('src/api/file', () => ({
  getFileUsagesCount: vi.fn().mockResolvedValue({ data: 0 }),
  getFileUsagesData: vi.fn().mockResolvedValue({ data: [] })
}))
vi.mock('src/utils/dialog', () => ({ confirmOperation: vi.fn(), showDialog: vi.fn(), showComponentDialog: vi.fn() }))
vi.mock('src/components/uploader/FilesUploaderPopup.vue', () => ({ default: { template: '<div />' } }))
vi.mock('src/pages/sendingManager/fileManager/useAttachmentContextMenu', () => ({
  useAttachmentContextMenu: () => ({ attachmentContextMenuItems: [] })
}))

beforeAll(() => {
  Object.entries({ computed, nextTick, onMounted, ref, shallowRef, watch }).forEach(([name, vueApi]) => {
    vi.stubGlobal(name, vueApi)
  })
})

afterAll(() => {
  vi.unstubAllGlobals()
})

it('drags the category pane and restores its width after collapsing it', async () => {
  const wrapper = mount(AttachmentManager, {
    shallow: true,
    global: {
      stubs: { CollapseLeft: false, QSplitter: false, QTooltip: true }
    }
  })
  await flushPromises()
  const splitter = wrapper.get<HTMLElement>('.q-splitter')
  vi.spyOn(splitter.element, 'getBoundingClientRect').mockReturnValue(DOMRect.fromRect({ width: 900 }))
  const categoryPane = wrapper.get<HTMLElement>('.q-splitter__before')
  const separator = wrapper.get('[role="separator"]')
  const collapseButton = wrapper.get('.collapse-bar')
  if (separator.attributes('aria-disabled') === 'true') await collapseButton.trigger('click')

  const initialWidth = parseInt(categoryPane.element.style.width, 10)
  await separator.get('.q-splitter__separator-area').trigger('mousedown', { clientX: initialWidth, button: 0, buttons: 1 })
  document.dispatchEvent(new MouseEvent('mousemove', { clientX: initialWidth + 10, buttons: 1 }))
  document.dispatchEvent(new MouseEvent('mousemove', { clientX: initialWidth + 40, buttons: 1 }))
  document.dispatchEvent(new MouseEvent('mouseup', { clientX: initialWidth + 40 }))
  await vi.waitFor(() => expect(separator.attributes('aria-valuenow')).toBe(String(initialWidth + 40)))
  expect(categoryPane.element.style.width).toBe(`${initialWidth + 40}px`)

  await collapseButton.trigger('click')
  expect(categoryPane.classes()).toContain('hidden')
  expect(separator.classes()).toContain('hidden')
  expect(separator.attributes('aria-disabled')).toBe('true')
  expect(wrapper.find('.q-splitter__after q-table-stub').exists()).toBe(true)

  await collapseButton.trigger('click')
  expect(categoryPane.classes()).not.toContain('hidden')
  expect(separator.classes()).not.toContain('hidden')
  expect(categoryPane.element.style.width).toBe(`${initialWidth + 40}px`)
  wrapper.unmount()
})
