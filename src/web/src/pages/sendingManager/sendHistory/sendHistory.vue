<template>
  <q-table class="full-height" :rows="rows" :columns="columns" row-key="id" virtual-scroll
    v-model:pagination="pagination" dense :loading="loading" :filter="filter" binary-state-sort selection="multiple"
    v-model:selected="selectedRows" @request="onTableRequest">
    <template v-slot:top-left>
      <div class="text-subtile1 text-primary">{{ t('sendHistory.title') }}</div>
    </template>

    <template v-slot:top-right>
      <SearchInput v-model="filter" />
    </template>

    <template v-slot:body-cell-index="props">
      <QTableIndex :props="props" />
      <ContextMenu v-model:selected-values="selectedRows" :items="sendingHistoryContextItems" :value="props.row" />
    </template>

    <template v-slot:body-cell-subjects="props">
      <q-td :props="props">
        <ClickableText :text="props.value" @click="openSendDetailDialog(props.row)" />
      </q-td>
    </template>

    <template v-slot:body-cell-status="props">
      <q-td :props="props">
        <StatusChip v-if="props.value !== 'Sending'" :status="props.value">
          <q-tooltip v-if="props.row.status === SendingGroupStatus.WaitingForQuotaReset">
            {{ t('sendHistory.quotaResetHint', {
              reason: props.row.statusReason, date: formatDate(props.row.resumeAtUtc)
            }) }}
          </q-tooltip>
        </StatusChip>
        <div v-if="props.row.partialSuccessCount">{{ t('sendDetail.partial') }} {{ props.row.partialSuccessCount }}</div>
        <div v-if="props.row.awaitingConfirmationCount">{{ t('sendDetail.confirmation') }} {{ props.row.awaitingConfirmationCount }}</div>
        <LinearProgress class="full-width" v-if="props.value === 'Sending'" :value="props.row.progress" :width="60"></LinearProgress>
      </q-td>
    </template>

    <template v-slot:body-cell-sendingType="props">
      <q-td :props="props">
        <StatusChip :status="props.value"></StatusChip>
      </q-td>
    </template>
  </q-table>
</template>

<script lang="ts" setup>
import logger from 'loglevel'

import StatusChip from 'src/components/statusChip/StatusChip.vue'
import ClickableText from 'src/components/clickableText/ClickableText.vue'

import { formatDate } from 'src/utils/format'
import { t } from 'src/i18n/helpers'

import type { QTableColumn } from 'quasar'
import { useQTable, useQTableIndex } from 'src/compositions/qTableUtils'
import type { IRequestPagination, TTableFilterObject } from 'src/compositions/types'
import SearchInput from 'src/components/searchInput/SearchInput.vue'

import type { ISendingGroupHistory, ISendingGroupInfo } from 'src/api/sendingGroup'
import { getSendingGroupsCount, getEmailTemplatesData, sendingGroupStatusNames, SendingGroupStatus, SendingGroupType } from 'src/api/sendingGroup'

const { indexColumn, QTableIndex } = useQTableIndex()
import { formatSuccessRate, getSendingProgress } from './sendingStatistics'
const columns = computed<QTableColumn[]>(() => [
  indexColumn,
  {
    name: 'id',
    label: 'ID',
    align: 'center',
    field: 'id',
    sortable: true
  },
  {
    name: 'subjects',
    required: true,
    label: t('sendHistory.subject'),
    align: 'left',
    field: 'subjects',
    sortable: true,
    format: v => v.replace('\n', ';')
  },
  {
    name: 'sendingType',
    required: true,
    label: t('sendHistory.type'),
    align: 'left',
    field: 'sendingType',
    sortable: true,
    format: v => SendingGroupType[v] as string
  },
  {
    name: 'templatesCount',
    required: true,
    label: t('sendHistory.templateCount'),
    align: 'left',
    field: 'templatesCount'
  },
  {
    name: 'senderAccountCount',
    required: true,
    label: t('sendHistory.senderAccountCount'),
    align: 'left',
    field: 'senderAccountCount'
  },
  {
    name: 'totalCount',
    required: true,
    label: t('sendHistory.recipientCount'),
    align: 'left',
    field: 'totalCount',
    sortable: true
  },
  {
    name: 'sentCount',
    required: true,
    label: t('sendHistory.sentCount'),
    align: 'left',
    field: 'sentCount',
    sortable: true
  },
  {
    name: 'successCount',
    required: true,
    label: t('sendHistory.successCount'),
    align: 'left',
    field: 'successCount',
    sortable: true
  },
  {
    name: 'successPercent',
    required: true,
    label: t('sendHistory.successRate'),
    align: 'left',
    field: 'successCount',
    sortable: false,
    format: formatSuccessRate
  },
  {
    name: 'createDate',
    required: false,
    label: t('sendHistory.startDate'),
    align: 'left',
    field: v => v,
    format: (value: ISendingGroupInfo) => {
      if (value.sendingType === SendingGroupType.Scheduled) return formatDate(value.scheduleDate)
      return formatDate(value.createDate)
    },
    sortable: true
  }, {
    name: 'status',
    required: true,
    label: t('global.status'),
    align: 'center',
    field: 'status',
    sortable: true,
    format: v => sendingGroupStatusNames[v as keyof typeof sendingGroupStatusNames] ?? t('sendHistory.unknown')
  }
])


async function getRowsNumberCount(filterObj: TTableFilterObject) {
  const { data } = await getSendingGroupsCount(filterObj.filter)
  return data || 0
}

async function onRequest(filterObj: TTableFilterObject, pagination: IRequestPagination) {
  const { data } = await getEmailTemplatesData(filterObj.filter, pagination)
  return (data || []).map(row => ({ ...row, progress: getSendingProgress(row.sentCount, row.totalCount) }))
}

const { pagination, rows, filter, onTableRequest, loading,
  selectedRows, deleteRowById
} = useQTable<ISendingGroupHistory>({
  sortBy: 'id',
  descending: true,
  getRowsNumberCount,
  onRequest
})

// 右键菜单
import ContextMenu from 'src/components/contextMenu/ContextMenu.vue'
import { useContextMenu } from './sendingHistoryContext'
const { openSendDetailDialog, sendingHistoryContextItems } = useContextMenu(deleteRowById)

/**
 * 进度与状态显示
 */

// 注册进度获取回调
import { subscribeOne } from 'src/signalR/signalR'
import type { ISendingGroupProgressArg } from 'src/signalR/types'
import { SendingGroupProgressType, UzonMailClientMethods } from 'src/signalR/types'

// 进度变化
function onSendingGroupProgressChanged(arg: ISendingGroupProgressArg) {
  logger.debug('[SendHistory] onSendingGroupProgressChanged:', arg, arg.progressType === SendingGroupProgressType.start)
  const row = rows.value.find(r => r.id === arg.sendingGroupId)
  if (!row) return

  row.totalCount = arg.total
  row.successCount = arg.successCount
  row.sentCount = arg.sentCount
  row.status = arg.status

  if (arg.progressType === SendingGroupProgressType.end) {
    row.progress = 1
    // 不提示成功，因为全局进度条也在监听事件，由全局发出通知即可
    // notifySuccess(`邮件组 ${arg.sendingGroupId} 发送完成`)
    return
  }

  // 更新进度
  row.progress = getSendingProgress(arg.sentCount, arg.total)
}
subscribeOne(UzonMailClientMethods.sendingGroupProgressChanged, onSendingGroupProgressChanged)
</script>

<style lang="scss" scoped></style>
