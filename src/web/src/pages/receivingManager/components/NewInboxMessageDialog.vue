<template>
  <q-dialog ref="dialogRef" @hide="onDialogHide" :persistent="isSending">
    <q-card style="width: 720px; max-width: 95vw">
      <TitleBar :title="t('pages.receivingManagement.newMessage')" @close="onCancel" />
      <div class="q-pa-sm column q-gutter-y-sm">
        <div class="text-weight-medium">{{ address.name ? address.name + ' · ' : '' }}{{ address.email }}</div>
        <q-select v-model="senderId" :options="senders" option-label="email" option-value="id" emit-value map-options
          dense options-dense outlined hide-bottom-space :label="t('pages.receivingManagement.sender')" />
        <MailReplyEditor ref="editor" v-model:subject="subject" v-model:html-body="body" :is-sending="isSending" @submit="onSend">
          <template #actions>
            <CommonBtn icon="article" flat :tooltip="t('pages.receivingManagement.insertTemplate')" @click="onInsertTemplate" />
          </template>
        </MailReplyEditor>
      </div>
    </q-card>
  </q-dialog>
</template>

<script setup lang="ts">
import { uid, useDialogPluginComponent } from 'quasar'
import TitleBar from 'src/components/windowLike/TitleBar.vue'
import MailReplyEditor from 'src/components/mailMessage/MailReplyEditor.vue'
import { hasEditorContent } from 'src/components/mailMessage/mailReplyContent'
import { getInboxSenders, sendNewInboxMessage, type IInboxAddress, type IInboxSender } from 'src/api/mailConversation'
import { notifyError, notifySuccess, showComponentDialog } from 'src/utils/dialog'
import { t } from 'src/i18n/helpers'
import TemplatePickerDialog from './TemplatePickerDialog.vue'

const { address, preferredSender } = defineProps<{ address: IInboxAddress, preferredSender?: number }>()
defineEmits([...useDialogPluginComponent.emits])
const { dialogRef, onDialogHide, onDialogOK, onDialogCancel } = useDialogPluginComponent()
const requestId = uid()
const editor = ref<InstanceType<typeof MailReplyEditor>>()
const senderId = ref<number>()
const senders = ref<IInboxSender[]>([])
const subject = ref('')
const body = ref('')
const isSending = ref(false)

onMounted(async () => {
  senders.value = (await getInboxSenders()).data.filter(sender => sender.email.toLowerCase() !== address.email.toLowerCase())
  senderId.value = senders.value.find(sender => sender.id === preferredSender)?.id
    ?? (senders.value.length === 1 ? senders.value[0]?.id : undefined)
})

function onCancel() {
  if (!isSending.value) onDialogCancel()
}

async function onInsertTemplate() {
  const target = editor.value
  const restoreCursor = target?.captureInsertionPoint()
  const sender = senders.value.find(item => item.id === senderId.value)
  const result = await showComponentDialog<string>(TemplatePickerDialog, { context: {
    senderEmail: sender?.email, senderName: sender?.name, recipientEmail: address.email, recipientName: address.name,
    subject: subject.value, body: body.value
  } })
  if (!result.ok || !result.data) return
  restoreCursor?.()
  target?.insertHtml(result.data)
}

async function onSend() {
  if (isSending.value) return
  if (!senderId.value || !subject.value.trim() || !hasEditorContent(body.value)) {
    notifyError(t('pages.receivingManagement.completeNewMessage'))
    return
  }
  isSending.value = true
  try {
    const { data } = await sendNewInboxMessage({ requestId, emailAccountId: senderId.value, recipient: address.email,
      subject: subject.value, htmlBody: body.value })
    notifySuccess(t('pages.receivingManagement.sent'))
    onDialogOK(data.conversationId)
  } finally {
    isSending.value = false
  }
}
</script>
