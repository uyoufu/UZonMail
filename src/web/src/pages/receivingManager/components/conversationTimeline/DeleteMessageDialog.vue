<template>
  <q-dialog ref="dialogRef" @hide="onDialogHide" :persistent="isDeleting">
    <q-card>
      <TitleBar :title="t('pages.receivingManagement.deleteMessage')" @close="onCancel" />
      <q-card-section class="q-pa-sm">
        <div>{{ t('pages.receivingManagement.deleteMessageConfirm') }}</div>
        <q-checkbox v-if="message.hasServerCopy" v-model="deleteOnServer" dense :disable="isDeleting"
          :label="t('pages.receivingManagement.deleteOnServer')" />
      </q-card-section>
      <q-card-actions align="right">
        <CommonBtn flat :label="t('cancel')" :disable="isDeleting" @click="onCancel" />
        <CommonBtn color="negative" icon="delete" :loading="isDeleting" :label="t('pages.receivingManagement.deleteMessage')" @click="onDelete" />
      </q-card-actions>
    </q-card>
  </q-dialog>
</template>

<script setup lang="ts">
import { useDialogPluginComponent } from 'quasar'
import TitleBar from 'src/components/windowLike/TitleBar.vue'
import { deleteInboxMessage, type IMailMessage } from 'src/api/mailConversation'
import { t } from 'src/i18n/helpers'

const { message } = defineProps<{ message: IMailMessage }>()
defineEmits([...useDialogPluginComponent.emits])
const { dialogRef, onDialogHide, onDialogOK, onDialogCancel } = useDialogPluginComponent()
const deleteOnServer = ref(false)
const isDeleting = ref(false)

function onCancel() {
  if (!isDeleting.value) onDialogCancel()
}

async function onDelete() {
  if (isDeleting.value) return
  isDeleting.value = true
  try {
    await deleteInboxMessage(message.id, deleteOnServer.value)
    onDialogOK()
  } finally {
    isDeleting.value = false
  }
}
</script>
