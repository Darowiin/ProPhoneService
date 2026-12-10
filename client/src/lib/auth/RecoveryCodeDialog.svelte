<script lang="ts">
	import { session } from './session.svelte.ts';
	import Button from '#lib/components/Button.svelte';

	let dialog: HTMLDialogElement;
	$effect(() => {
		if (session.recoveryCode) dialog.showModal();
		else dialog.close();
	});
</script>

<dialog bind:this={dialog} aria-labelledby="recovery-title" oncancel={(event) => event.preventDefault()}>
	<h2 id="recovery-title">Сохраните резервный код</h2>
	<p>Он понадобится для восстановления кабинета, если вы потеряете доступ к VK. Скопируйте его в менеджер паролей или запишите и храните в безопасном месте.</p>
	<code>{session.recoveryCode ?? ''}</code>
	<Button onclick={() => session.dismissRecoveryCode()}>Я сохранил код</Button>
</dialog>

<style>
	dialog { margin: auto; width: min(90vw, 30rem); padding: 2rem; border: 1px solid var(--border); border-radius: 16px; background: var(--surface); color: inherit; }
	dialog::backdrop { background: rgb(0 0 0 / 55%); }
	p { margin: 1rem 0; }
	code { display: block; overflow-wrap: anywhere; user-select: all; margin-bottom: 1.5rem; }
</style>
