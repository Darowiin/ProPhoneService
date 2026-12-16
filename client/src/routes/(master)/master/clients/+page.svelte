<script lang="ts">
	import { workshop } from '../../../../mocks/db.ts';
	import { fetchMasterClients, type MasterClientsPage } from '../../../../services/api.ts';

	let search = $state('');
	let page = $state(1);
	let result = $state<MasterClientsPage | null>(null);
	let loading = $state(true);
	let failed = $state(false);
	let retry = $state(0);
	const date = new Intl.DateTimeFormat('ru-RU', { dateStyle: 'medium', timeZone: workshop.timeZone });

	$effect(() => {
		const query = search.trim();
		const current = page;
		const controller = new AbortController();
		void retry;
		loading = true;
		failed = false;

		const timer = setTimeout(async () => {
			try {
				const data = await fetchMasterClients(query, current, controller.signal);
				if (!controller.signal.aborted) result = data;
			} catch {
				if (!controller.signal.aborted) failed = true;
			} finally {
				if (!controller.signal.aborted) loading = false;
			}
		}, query && current === 1 ? 300 : 0);

		return () => {
			clearTimeout(timer);
			controller.abort();
		};
	});

	function formatPhone(phone: string) {
		return phone.replace(/^\+7(\d{3})(\d{3})(\d{2})(\d{2})$/, '+7 ($1) $2-$3-$4');
	}
</script>

<header>
	<h1>Клиенты</h1>
	<input type="search" aria-label="Поиск по имени или телефону" placeholder="Имя или телефон"
		maxlength="100" bind:value={search} oninput={() => (page = 1)} />
</header>

<section aria-label="Список клиентов" aria-busy={loading}>
	{#if loading}
		<p role="status">Загружаем клиентов…</p>
	{:else if failed}
		<p role="alert">Не удалось загрузить клиентов. <button onclick={() => retry++}>Повторить</button></p>
	{:else if result && result.items.length}
		<table>
			<thead>
				<tr><th>Имя</th><th>Телефон</th><th>Заявок</th><th>Последняя заявка</th></tr>
			</thead>
			<tbody>
				{#each result.items as client (client.id)}
					<tr>
						<th scope="row">{client.name}</th>
						<td>
							{#if client.phone}
								<a href={'tel:' + client.phone}>{formatPhone(client.phone)}</a>
							{:else}
								<span>Телефон не указан</span>
							{/if}
						</td>
						<td><span class="mobile">Заявок </span>{client.orderCount}</td>
						<td>
							<span class="mobile">Последняя заявка </span>
							{client.lastOrderAt ? date.format(new Date(client.lastOrderAt)) : '—'}
						</td>
					</tr>
				{/each}
			</tbody>
		</table>
		<footer>
			<span>{(page - 1) * result.pageSize + 1}–{(page - 1) * result.pageSize + result.items.length} из {result.total}</span>
			{#if result.total > result.pageSize}
				<button disabled={page === 1} onclick={() => page--}>Назад</button>
				<button disabled={page * result.pageSize >= result.total} onclick={() => page++}>Далее</button>
			{/if}
		</footer>
	{:else}
		<p role="status">
			{search.trim() ? 'Клиенты не найдены.' : 'Клиентов пока нет.'}
			{#if search || page > 1}
				<button onclick={() => { search = ''; page = 1; }}>Показать всех</button>
			{/if}
		</p>
	{/if}
</section>

<style>
	header, footer { display: flex; align-items: center; gap: 16px; }
	header { flex-wrap: wrap; justify-content: space-between; margin-bottom: 24px; }
	h1 { font-size: 26px; letter-spacing: -0.02em; }
	input, section { background: var(--surface); border: 1px solid var(--border); }
	input { width: min(100%, 340px); border-radius: 10px; padding: 12px 16px; }
	section { border-radius: 16px; font-size: 14px; overflow: hidden; }
	table { width: 100%; border-collapse: collapse; text-align: left; }
	th, td, footer, p { padding: 16px 20px; }
	th { font-weight: 600; overflow-wrap: anywhere; }
	thead, span, p { color: var(--muted); }
	thead { background: var(--bg-muted); font-size: 13px; }
	tbody tr, footer { border-top: 1px solid var(--border); }
	a, button { color: var(--accent); white-space: nowrap; }
	button { font-weight: 600; }
	button:disabled { color: var(--muted); opacity: .6; }
	footer span { margin-right: auto; }
	.mobile { display: none; }
	@media (max-width: 1000px) {
		thead { display: none; }
		table, tbody, th, td { display: block; }
		tr { display: grid; padding: 16px 20px; gap: 6px; }
		tbody tr:first-child { border-top: 0; }
		th, td { padding: 0; }
		.mobile { display: inline; }
	}
</style>
