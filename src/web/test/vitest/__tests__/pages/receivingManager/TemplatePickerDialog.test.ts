import { flushPromises, mount } from '@vue/test-utils'
import { computed, onMounted, ref, watch } from 'vue'
import { afterEach, expect, it, vi } from 'vitest'
import TemplatePickerDialog from 'src/pages/receivingManager/components/TemplatePickerDialog.vue'

const { searchInboxTemplates } = vi.hoisted(() => ({ searchInboxTemplates: vi.fn() }))

vi.mock('src/i18n/helpers', () => ({ t: (key: string) => key }))
vi.mock('src/pages/receivingManager/components/inboxTemplateApi', () => ({ searchInboxTemplates, loadInboxTemplate: vi.fn() }))
vi.mock('src/pages/receivingManager/components/useInboxTemplatePreview', () => ({
  useInboxTemplatePreview: () => ({ onPreview: vi.fn() })
}))

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

it('filters templates by the search input and restores the list when cleared', async () => {
  vi.stubGlobal('computed', computed)
  vi.stubGlobal('onMounted', onMounted)
  vi.stubGlobal('ref', ref)
  vi.stubGlobal('watch', watch)
  vi.useFakeTimers()
  const welcome = { id: 1, name: 'Welcome template' }
  const plain = { id: 2, name: 'Plain template' }
  searchInboxTemplates.mockImplementation((query: string) => Promise.resolve({ data: query ? [welcome] : [welcome, plain] }))

  const dialog = mount(TemplatePickerDialog, {
    global: { stubs: { QDialog: { template: '<div><slot /></div>' }, TitleBar: true, CommonBtn: true } }
  })
  try {
    await flushPromises()
    expect(dialog.text()).toContain(plain.name)

    await dialog.get('input[aria-label="pages.receivingManagement.searchTemplate"]').setValue(' Welcome ')
    await vi.advanceTimersByTimeAsync(300)
    expect(searchInboxTemplates).toHaveBeenLastCalledWith('Welcome', 0)
    expect(dialog.text()).toContain(welcome.name)
    expect(dialog.text()).not.toContain(plain.name)

    await dialog.get('[aria-label="Clear"]').trigger('click')
    await flushPromises()
    expect(searchInboxTemplates).toHaveBeenLastCalledWith('', 0)
    expect(dialog.text()).toContain(plain.name)
  } finally {
    dialog.unmount()
  }
})
