<template>
  <aside class="column no-wrap full-height min-width-0">
    <div class="search-bar row no-wrap items-center q-pa-sm">
      <q-avatar color="primary" text-color="white" size="32px" class="cursor-pointer" tabindex="0">
        {{ receivingAccountLabel }}
        <q-menu auto-close>
          <q-list dense class="q-pa-xs">
            <q-item clickable :active="selectedAccountId === undefined" active-class="bg-blue-1 text-primary"
              @click="selectedAccountId = undefined">
              <q-item-section avatar><q-icon name="all_inbox" /></q-item-section>
              <q-item-section>{{ t('pages.receivingManagement.allAccounts') }}</q-item-section>
            </q-item>
            <q-item v-for="account in accounts" :key="account.emailAccountId" clickable :disable="!account.isSupported"
              :active="account.emailAccountId === selectedAccountId" active-class="bg-blue-1 text-primary"
              @click="selectedAccountId = account.emailAccountId">
              <q-item-section avatar><q-icon :name="account.isSupported ? 'mail' : 'error_outline'" /></q-item-section>
              <q-item-section>
                <q-item-label>{{ account.name || account.email }}</q-item-label>
                <q-item-label caption>{{ account.email }}</q-item-label>
              </q-item-section>
            </q-item>
          </q-list>
        </q-menu>
      </q-avatar>
      <q-input v-model="filter" dense outlined hide-bottom-space clearable debounce="300" class="col min-width-0"
        :placeholder="t('pages.receivingManagement.inboxSearch')">
        <template #prepend><q-icon name="search" /></template>
      </q-input>
      <CommonBtn icon="sync" flat :loading="isSyncing" :tooltip="t('pages.receivingManagement.sync')"
        @click="emit('sync')" />
    </div>
    <div class="q-px-sm q-pb-sm">
      <q-btn-toggle v-model="unreadOnly" dense flat spread toggle-color="primary" :options="unreadOptions" />
    </div>
    <div class="col height-0 relative-position hover-scroll">
      <q-list dense class="q-px-xs conversation-list">
        <q-item v-if="categoryId !== undefined" clickable class="border-radius-4 conversation-item"
          @click="categoryId = undefined">
          <q-item-section avatar><q-avatar color="grey-3" text-color="primary" icon="arrow_back" /></q-item-section>
          <q-item-section>{{ t('pages.receivingManagement.backToConversations') }}</q-item-section>
        </q-item>
        <q-item v-for="category in categories" :key="`category-${category.id}`" clickable
          class="border-radius-4 conversation-item" @click="onOpenCategory(category)">
          <q-item-section avatar><q-avatar color="grey-3" text-color="primary" icon="folder" /></q-item-section>
          <q-item-section class="min-width-0">
            <div class="row no-wrap items-center">
              <q-item-label class="text-weight-medium min-width-0" lines="1">{{ category.name }}</q-item-label>
              <ConversationRowStatus :priority="category.priority" :remark="category.remark"
                :is-pinned="category.isPinned" :is-muted="category.isMuted" @edit-remark="editCategoryRemark(category)" />
            </div>
            <div v-if="category.tags?.length" class="row">
              <MailTagChip v-for="tag in category.tags" :key="tag.id" :tag="tag" />
            </div>
          </q-item-section>
          <q-item-section v-if="category.hasUnread" side><q-badge rounded color="negative" /></q-item-section>
          <ContextMenu :items="categoryMenu" :value="category" />
        </q-item>
        <q-item-label v-if="addresses.length" header class="q-pa-sm conversation-item">{{
          t('pages.receivingManagement.addresses')
        }}</q-item-label>
        <q-item v-for="address in addresses" :key="address.email" class="q-px-sm" clickable
          @click="emit('compose', address)">
          <q-item-section avatar><q-icon name="alternate_email" color="secondary" /></q-item-section>
          <q-item-section class="min-width-0">
            <q-item-label lines="1">{{ address.name || address.email }}</q-item-label>
            <q-item-label v-if="address.name" lines="1" caption>{{ address.email }}</q-item-label>
            <div v-if="address.tags.length" class="row">
              <MailTagChip v-for="tag in address.tags" :key="tag.id" :tag="tag" />
            </div>
          </q-item-section>
          <ContextMenu v-if="address.contactId" :items="contactMenu"
            :value="{ id: address.contactId, email: address.email, displayName: address.name, tags: address.tags }" />
        </q-item>
        <CommonBtn v-if="hasMoreAddresses" flat icon="expand_more" :label="t('pages.receivingManagement.moreAddresses')"
          :loading="isLoading" @click="emit('more-addresses')" />
        <q-item v-for="conversation in conversations" :key="conversation.id" clickable
          class="border-radius-4 conversation-item" :active="conversation.id === selectedConversationId"
          active-class="bg-blue-1 text-primary" @click="emit('select', conversation)">
          <q-item-section avatar><q-avatar color="grey-3" text-color="primary" icon="person" /></q-item-section>
          <q-item-section class="min-width-0">
            <div class="row no-wrap items-center">
              <q-item-label class="text-weight-medium min-width-0" lines="1">{{ conversation.displayTitle || participantTitle(conversation) }}</q-item-label>
              <ConversationRowStatus :priority="conversation.priority" :remark="conversation.remark"
                :is-pinned="conversation.isPinned" :is-muted="conversation.isMuted" @edit-remark="editRemark(conversation)" />
            </div>
            <div v-if="conversation.participants.length > 1" class="row">
              <span v-for="contact in conversation.participants" :key="contact.id"
                class="contact-label text-caption q-mr-sm">
                {{ contact.displayName || contact.email }}
              </span>
            </div>
            <q-item-label caption lines="2">{{ conversation.lastMessagePreview ||
              t('pages.receivingManagement.noPreview')
            }}</q-item-label>
            <div v-if="conversationTags(conversation).length" class="row">
              <MailTagChip v-for="tag in conversationTags(conversation)" :key="tag.id" :tag="tag" />
            </div>
          </q-item-section>
          <q-item-section side top>
            <q-badge v-if="conversation.unreadCount" rounded color="negative">{{ conversation.unreadCount }}</q-badge>
            <q-badge v-else-if="conversation.isManuallyUnread" rounded color="negative" />
            <span class="text-caption text-grey-7 q-mt-xs">{{ formatDate(conversation.lastMessageAtUtc, 'MM-DD')
            }}</span>
          </q-item-section>
          <ContextMenu :items="conversationMenu" :value="conversation" />
        </q-item>
        <q-item v-if="!isLoading && conversations.length === 0 && addresses.length === 0 && categories.length === 0" class="text-grey-7">
          <q-item-section class="items-center q-py-xl">
            <q-icon name="mark_email_read" size="40px" class="q-mb-sm" />
            <q-item-label>{{ t('pages.receivingManagement.empty') }}</q-item-label>
          </q-item-section>
        </q-item>
        <CommonBtn v-if="hasMoreConversations" flat icon="expand_more"
          :label="t('pages.receivingManagement.moreConversations')" :loading="isLoading"
          @click="emit('more-conversations')" />
      </q-list>
      <q-inner-loading :showing="isLoading" color="primary" />
    </div>
  </aside>
</template>

<script setup lang="ts">
import CommonBtn from 'src/components/buttons/CommonBtn.vue'
import ContextMenu from 'src/components/contextMenu/ContextMenu.vue'
import ConversationRowStatus from './ConversationRowStatus.vue'
import MailTagChip from './tags/MailTagChip.vue'
import { useContactMenu } from './tags/useContactMenu'
import { useConversationMenu } from './useConversationMenu'
import { useConversationCategoryMenu } from './useConversationCategoryMenu'
import type { IInboxAddress, IMailConversation, IMailConversationCategory, IReceivingAccount } from 'src/api/mailConversation'
import { formatDate } from 'src/utils/format'
import { useI18n } from 'vue-i18n'

const selectedAccountId = defineModel<number | undefined>('selectedAccountId')
const filter = defineModel<string>('filter', { default: '' })
const unreadOnly = defineModel<boolean>('unreadOnly', { default: false })
const categoryId = defineModel<number | undefined>('categoryId')
const props = defineProps<{
  categories: IMailConversationCategory[]
  accounts: IReceivingAccount[]
  conversations: IMailConversation[]
  selectedConversationId?: number
  isLoading: boolean
  isSyncing: boolean
  addresses: IInboxAddress[]
  hasMoreAddresses: boolean
  hasMoreConversations: boolean
}>()
const emit = defineEmits<{
  select: [conversation: IMailConversation]
  sync: []
  compose: [address: IInboxAddress]
  'tags-saved': []
  'more-addresses': []
  'more-conversations': []
}>()
const { t } = useI18n()
const { menu: conversationMenu, editRemark } = useConversationMenu(() => emit('tags-saved'))
const { menu: categoryMenu, editRemark: editCategoryRemark, clearManualUnread } =
  useConversationCategoryMenu(() => emit('tags-saved'))
const contactMenu = useContactMenu(() => emit('tags-saved'))

async function onOpenCategory(category: IMailConversationCategory) {
  categoryId.value = category.id
  await clearManualUnread(category)
}

const unreadOptions = computed(() => [
  { label: t('pages.receivingManagement.all'), value: false },
  { label: t('pages.receivingManagement.unread'), value: true }
])
const receivingAccountLabel = computed(() => {
  const account = props.accounts.find(value => value.emailAccountId === selectedAccountId.value)
  const displayName = account?.name || account?.email || t('pages.receivingManagement.allAccounts')
  return displayName.slice(0, 1).toLocaleUpperCase()
})

function participantTitle(conversation: IMailConversation): string {
  return conversation.participants.map(contact => contact.displayName || contact.email).join(', ')
}

function conversationTags(conversation: IMailConversation) {
  return [...new Map(conversation.participants.flatMap(contact => contact.tags).map(tag => [tag.id, tag])).values()]
}
</script>

<style scoped lang="scss">
aside {
  width: 100%;
  overflow: hidden;
  container-type: inline-size;

  .conversation-item {
    padding: 8px 12px;
  }
}

.conversation-list {
  overflow-x: clip;
}

.search-bar {
  gap: 6px;
}

@container (max-width: 200px) {
  .search-bar :deep(.q-field__prepend) {
    display: none;
  }

  .search-bar :deep(.q-field__control) {
    padding-inline: 6px;
  }
}

.contact-label {
  max-width: 100%;
  overflow-wrap: anywhere;
}

:deep(.q-btn-toggle) {
  flex-wrap: wrap;
}

:deep(.q-item__section--avatar) {
  min-width: 36px;
  padding-right: 8px;
}
</style>
