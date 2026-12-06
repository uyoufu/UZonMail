import { flushPromises, mount } from '@vue/test-utils'
import { Quasar } from 'quasar'
import { computed, defineComponent, h, ref } from 'vue'
import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest'
import ContextMenu from 'src/components/contextMenu/ContextMenu.vue'
import { ContextMenuIcon, type IActionContext, type IContextMenuItem } from 'src/components/contextMenu/types'

interface TestContextValue {
  id: number
  name: string
}

const SlotStub = defineComponent({
  setup(_, { slots }) {
    return () => h('div', slots.default?.())
  }
})

const IconStub = defineComponent({
  props: {
    name: {
      type: String,
      required: true
    }
  },
  setup(props) {
    return () => h('i', { 'data-icon': props.name })
  }
})

function mountContextMenu(
  items: IContextMenuItem<TestContextValue>[],
  value: TestContextValue,
  selectedValues: TestContextValue[] = []
) {
  // Vue Test Utils 会丢失泛型 SFC 的类型参数，转换仅限定在测试挂载边界。
  const mountItems = items as unknown as IContextMenuItem<object>[]
  return mount(ContextMenu, {
    props: { items: mountItems, value, selectedValues },
    global: {
      stubs: {
        QMenu: SlotStub,
        QList: SlotStub,
        QItem: SlotStub,
        QIcon: IconStub,
        QItemSection: SlotStub,
        AsyncTooltip: true
      }
    }
  })
}

describe('ContextMenu', () => {
  beforeAll(() => {
    vi.stubGlobal('computed', computed)
    vi.stubGlobal('ref', ref)
  })

  afterAll(() => {
    vi.unstubAllGlobals()
  })

  it('uses the current value when there is no selection', async () => {
    const currentValue = { id: 1, name: 'current' }
    let receivedContext: IActionContext<TestContextValue> | undefined
    const onClick = vi.fn((_value: TestContextValue, context: IActionContext<TestContextValue>) => {
      receivedContext = context
    })
    const wrapper = mountContextMenu([{ name: 'open', label: 'Open', onClick }], currentValue)

    await wrapper.get('.active-item').trigger('click')
    await flushPromises()

    expect(onClick).toHaveBeenCalledWith(currentValue, expect.any(Object))
    expect(receivedContext?.targetValues).toEqual([currentValue])
  })

  it('prefers all selected values and can clear the parent selection', async () => {
    const currentValue = { id: 1, name: 'current' }
    const selectedValues = [
      { id: 2, name: 'selected-1' },
      { id: 3, name: 'selected-2' }
    ]
    let receivedContext: IActionContext<TestContextValue> | undefined
    const items: IContextMenuItem<TestContextValue>[] = [{
      name: 'delete',
      label: 'Delete',
      onClick: (_value, context) => {
        receivedContext = context
      }
    }]
    const wrapper = mountContextMenu(items, currentValue, selectedValues)

    await wrapper.get('.active-item').trigger('click')
    await flushPromises()

    expect(receivedContext?.targetValues).toEqual(selectedValues)
    receivedContext?.clearSelection()
    expect(wrapper.emitted('update:selectedValues')).toEqual([[[]]])
  })

  it('keeps existing single-argument menu callbacks compatible', async () => {
    const currentValue = { id: 1, name: 'current' }
    const onClick = vi.fn((value: TestContextValue) => {
      expect(value).toBe(currentValue)
    })
    const wrapper = mountContextMenu([{ name: 'open', label: 'Open', onClick }], currentValue)

    await wrapper.get('.active-item').trigger('click')
    await flushPromises()

    expect(onClick).toHaveBeenCalledWith(currentValue, expect.any(Object))
  })

  it('renders the configured menu icon', () => {
    const currentValue = { id: 1, name: 'current' }
    const wrapper = mountContextMenu([
      { name: 'edit', label: 'Edit', icon: ContextMenuIcon.edit, onClick: vi.fn() }
    ], currentValue)

    expect(wrapper.get('[data-icon]').attributes('data-icon')).toBe(ContextMenuIcon.edit)
  })

  it.each([true, false])('opens with the configured trigger (openOnClick=%s)', async (openOnClick) => {
    const keepOpen = { name: 'next', label: 'Next message', onClick: vi.fn(() => false) }
    const openDialog = { name: 'details', label: 'Details', closeOnClick: true, onClick: vi.fn() }
    const isOpen = ref(false)
    const wrapper = mount(defineComponent(() => () => h('button', [
      h(ContextMenu, {
        openOnClick,
        items: [keepOpen, openDialog],
        modelValue: isOpen.value,
        'onUpdate:modelValue': value => { isOpen.value = value }
      })
    ])), {
      attachTo: document.body,
      global: { plugins: [Quasar], stubs: { AsyncTooltip: true } }
    })

    try {
      await wrapper.get('button').trigger(openOnClick ? 'contextmenu' : 'click')
      expect(isOpen.value).toBe(false)
      await wrapper.get('button').trigger(openOnClick ? 'click' : 'contextmenu')
      expect(isOpen.value).toBe(true)
      if (openOnClick) {
        document.querySelector<HTMLElement>('.q-menu .active-item:first-child')?.click()
        await flushPromises()
        expect(keepOpen.onClick).toHaveBeenCalledOnce()
        expect(isOpen.value).toBe(true)
      }
      document.querySelector<HTMLElement>('.q-menu .active-item:last-child')?.click()
      await flushPromises()
      expect(openDialog.onClick).toHaveBeenCalledOnce()
      expect(isOpen.value).toBe(false)
    } finally {
      wrapper.unmount()
    }
  })
})
