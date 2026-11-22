import { flushPromises, mount } from '@vue/test-utils'
import { computed, defineComponent, h, nextTick, ref, watch } from 'vue'
import { afterAll, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import type * as MailConversationModule from 'src/api/mailConversation'
import type * as QuasarModule from 'quasar'
import type * as VueI18nModule from 'vue-i18n'
import { MailMessageDirection, MailReplyMode, getMailContent, getMailReplyRecipients, sendMailConversationMessage } from 'src/api/mailConversation'
import type { IMailConversation, IMailMessage } from 'src/api/mailConversation'
import ReplyComposer from 'src/pages/receivingManager/components/ReplyComposer.vue'
import MailReplyEditor from 'src/components/mailMessage/MailReplyEditor.vue'

vi.mock('quasar', async (importOriginal) => {
  const quasar = await importOriginal<typeof QuasarModule>()
  return {
    ...quasar,
    morph: ({ onToggle }: { onToggle: () => void }) => onToggle()
  }
})

vi.mock('vue-i18n', async (importOriginal) => {
  const vueI18n = await importOriginal<typeof VueI18nModule>()
  return {
    ...vueI18n,
    useI18n: () => ({ t: (key: string) => key })
  }
})

vi.mock('src/api/mailConversation', async (importOriginal) => {
  const mailConversation = await importOriginal<typeof MailConversationModule>()
  return {
    ...mailConversation,
    getMailContent: vi.fn(),
    getMailReplyRecipients: vi.fn(),
    sendMailConversationMessage: vi.fn()
  }
})

vi.mock('src/utils/dialog', () => ({
  notifyError: vi.fn(),
  notifySuccess: vi.fn(),
  showComponentDialog: vi.fn()
}))

const SlotStub = defineComponent({
  setup(_, { slots }) {
    return () => h('div', slots.default?.())
  }
})

const ChipStub = defineComponent({
  name: 'QChip',
  setup(_, { slots }) {
    return () => h('div', slots.default?.())
  }
})

const EditorStub = defineComponent({
  emits: ['update:modelValue', 'submit'],
  setup(_, { emit, expose }) {
    expose({ focus: vi.fn(), runCmd: vi.fn() })
    return () => h('button', { class: 'q-editor-stub', onClick: () => emit('submit') })
  }
})

const ToggleStub = defineComponent({
  props: { options: { type: Array<{ label: string, value: MailReplyMode, slot: string }>, required: true } },
  emits: ['update:modelValue'],
  setup(props, { emit, slots }) {
    return () => h('div', { class: 'reply-toggle' }, props.options.map(option =>
      h('button', { onClick: () => emit('update:modelValue', option.value) }, [option.label, slots[option.slot]?.()])
    ))
  }
})

const CommonButtonStub = defineComponent({
  props: {
    icon: {
      type: String,
      required: true
    }
  },
  emits: ['click'],
  setup(props, { emit }) {
    return () => h('button', {
      'data-icon': props.icon,
      onClick: () => emit('click')
    })
  }
})

const firstConversation: IMailConversation = {
  id: 1,
  emailAccountId: 1,
  emailAccount: 'sender@example.com',
  conversationType: 0,
  displayTitle: 'First conversation',
  lastMessageAtUtc: '2026-09-11T00:00:00Z',
  unreadCount: 0,
  participants: []
}

const secondConversation: IMailConversation = {
  ...firstConversation,
  id: 2,
  displayTitle: 'Second conversation'
}

const firstMessage: IMailMessage = {
  id: 101,
  direction: MailMessageDirection.Incoming,
  subject: 'First subject',
  occurredAtUtc: '2026-09-11T00:00:00Z',
  isRead: true,
  hasThreadReplies: false,
  from: [],
  to: [],
  cc: [],
  attachments: []
}

const secondMessage: IMailMessage = {
  ...firstMessage,
  id: 202,
  subject: 'Second subject'
}

function mountReplyComposer() {
  return mount(ReplyComposer, {
    props: {
      conversation: firstConversation,
      messages: [firstMessage]
    },
    global: {
      stubs: {
        AsyncTooltip: { props: ['tooltip'], template: '<span>{{ [tooltip].flat().join(" ") }}</span>' },
        CommonBtn: CommonButtonStub,
        QBtnToggle: ToggleStub,
        QChip: ChipStub,
        QEditor: EditorStub,
        QFab: SlotStub,
        QFabAction: SlotStub,
        QInput: SlotStub
      }
    }
  })
}

describe('ReplyComposer', () => {
  const sender = { email: 'contact@example.test' }
  const copy = { email: 'copy@example.test' }
  const singleRecipient = { reply: [sender], replyAll: [sender] }
  const groupRecipients = { reply: [sender], replyAll: [sender, copy] }

  beforeEach(() => {
    vi.clearAllMocks()
    vi.mocked(getMailReplyRecipients).mockResolvedValue({ code: 200, ok: true, message: '', data: singleRecipient })
  })
  beforeAll(() => {
    vi.stubGlobal('computed', computed)
    vi.stubGlobal('nextTick', nextTick)
    vi.stubGlobal('ref', ref)
    vi.stubGlobal('watch', watch)
  })

  afterAll(() => vi.unstubAllGlobals())

  it('stays hidden until the user starts a reply', async () => {
    const wrapper = mountReplyComposer()

    expect(wrapper.find('.q-editor-stub').exists()).toBe(false)

    await (wrapper.vm as unknown as { startReply: (message: IMailMessage) => Promise<void> }).startReply(firstMessage)
    await flushPromises()

    expect(wrapper.find('.q-editor-stub').exists()).toBe(true)
  })

  it('restores the expanded reply draft after returning to its conversation', async () => {
    const wrapper = mountReplyComposer()
    const replyComposer = wrapper.vm as unknown as { startReply: (message: IMailMessage) => Promise<void> }

    await replyComposer.startReply(firstMessage)
    await wrapper.setProps({ conversation: secondConversation, messages: [secondMessage] })
    await flushPromises()
    expect(wrapper.find('.q-editor-stub').exists()).toBe(false)

    await wrapper.setProps({ conversation: firstConversation, messages: [firstMessage] })
    await flushPromises()

    expect(wrapper.find('.q-editor-stub').exists()).toBe(true)
  })

  it('restores normal height before collapsing and keeps the edited reply subject and target', async () => {
    const wrapper = mountReplyComposer()
    await wrapper.vm.startReply(firstMessage)
    wrapper.getComponent(MailReplyEditor).vm.$emit('update:subject', 'Edited reply subject')
    await wrapper.get('[data-icon="keyboard_arrow_up"]').trigger('click')
    expect(wrapper.classes()).toContain('reply-composer--full')

    await wrapper.get('[data-icon="keyboard_arrow_down"]').trigger('click')
    expect(wrapper.classes()).not.toContain('reply-composer--full')
    expect(wrapper.find('.q-editor-stub').exists()).toBe(true)

    await wrapper.get('[data-icon="keyboard_arrow_down"]').trigger('click')
    expect(wrapper.find('.q-editor-stub').exists()).toBe(false)
    expect(wrapper.text()).toContain('Edited reply subject')
    expect(wrapper.vm.replyingMessageId).toBe(firstMessage.id)

    await wrapper.get('[data-icon="reply"]').trigger('click')
    expect(wrapper.getComponent(MailReplyEditor).props('subject')).toBe('Edited reply subject')
  })

  it('restores drafts by reply target and sends using that message ID', async () => {
    vi.mocked(getMailContent).mockResolvedValue({ data: { conversationMessageId: firstMessage.id, textBody: 'Original content', attachments: [] } } as never)
    vi.mocked(sendMailConversationMessage).mockResolvedValue({} as never)
    const wrapper = mountReplyComposer()
    await wrapper.setProps({ messages: [firstMessage, secondMessage] })
    const replyComposer = wrapper.vm as unknown as { startReply: (message: IMailMessage) => Promise<void> }

    await replyComposer.startReply(firstMessage)
    wrapper.findComponent(EditorStub).vm.$emit('update:modelValue', '<p>First target draft</p>')
    await flushPromises()
    await replyComposer.startReply(secondMessage)
    wrapper.findComponent(EditorStub).vm.$emit('update:modelValue', '<p>Second target draft</p>')
    await flushPromises()
    await replyComposer.startReply(firstMessage)
    await wrapper.get('[data-icon="send"]').trigger('click')
    await flushPromises()

    expect(sendMailConversationMessage).toHaveBeenCalledWith(firstConversation.id, expect.objectContaining({
      replyToMessageId: firstMessage.id,
      htmlBody: expect.stringContaining('First target draft')
    }))
  })

  it('shows each mode’s addresses and normalizes a restored draft when the selection is hidden', async () => {
    vi.mocked(getMailReplyRecipients).mockResolvedValueOnce({ code: 200, ok: true, message: '', data: groupRecipients })
    const wrapper = mountReplyComposer()
    await wrapper.vm.startReply(firstMessage)
    await flushPromises()
    const options = wrapper.findAll('.reply-toggle button')
    expect(options[0]?.text()).toContain(sender.email)
    expect(options[0]?.text()).not.toContain(copy.email)
    expect(options[1]?.text()).toContain(copy.email)
    await options[1]?.trigger('click')
    wrapper.findComponent(EditorStub).vm.$emit('update:modelValue', '<p>Keep my draft</p>')
    await wrapper.vm.startReply(secondMessage)
    await wrapper.vm.startReply(firstMessage)
    await flushPromises()
    expect(wrapper.find('.reply-toggle').exists()).toBe(false)
    await wrapper.get('[data-icon="send"]').trigger('click')
    await flushPromises()
    expect(sendMailConversationMessage).toHaveBeenCalledWith(firstConversation.id, expect.objectContaining({
      replyMode: MailReplyMode.Reply,
      htmlBody: expect.stringContaining('Keep my draft')
    }))
  })

  it('ignores a late recipient list and reloads after a failed request', async () => {
    const { promise, resolve } = Promise.withResolvers<Awaited<ReturnType<typeof getMailReplyRecipients>>>()
    vi.mocked(getMailReplyRecipients).mockReturnValueOnce(promise).mockRejectedValueOnce(new Error('Offline'))
    const wrapper = mountReplyComposer()
    await wrapper.vm.startReply(firstMessage)
    await wrapper.vm.startReply(secondMessage)
    await flushPromises()
    resolve({ code: 200, ok: true, message: '', data: groupRecipients })
    await flushPromises()
    expect(wrapper.find('.reply-toggle').exists()).toBe(false)
    expect(wrapper.get('[role="status"]').text()).toContain('replyRecipientsUnavailable')
    await wrapper.get('[data-icon="refresh"]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[role="status"]').exists()).toBe(false)
    expect(getMailReplyRecipients).toHaveBeenLastCalledWith(firstConversation.id, secondMessage.id, expect.any(AbortSignal))
  })

  it('navigates to the cited mail and removes the quote without changing the reply target', async () => {
    const wrapper = mountReplyComposer()
    await wrapper.vm.startReply(firstMessage)
    await flushPromises()
    const chip = wrapper.getComponent({ name: 'QChip' })
    expect(chip.text()).toContain(firstMessage.subject)
    chip.vm.$emit('click')
    expect(wrapper.emitted('view-quoted-message')).toEqual([[firstMessage]])
    chip.vm.$emit('remove')
    await nextTick()
    expect(wrapper.find('.reply-composer__quote').exists()).toBe(false)
    wrapper.findComponent(EditorStub).vm.$emit('update:modelValue', '<p>My reply</p>')
    await nextTick()
    await wrapper.get('[data-icon="send"]').trigger('click')
    await flushPromises()
    expect(getMailContent).not.toHaveBeenCalled()
    expect(sendMailConversationMessage).toHaveBeenCalledWith(firstConversation.id, expect.objectContaining({
      replyToMessageId: firstMessage.id,
      htmlBody: '<p>My reply</p>'
    }))
  })
})
