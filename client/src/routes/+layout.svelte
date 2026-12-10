<script lang="ts">
	import '../app.css';
	import RecoveryCodeDialog from '#lib/auth/RecoveryCodeDialog.svelte';
	import { initSession } from '#lib/auth/session.svelte.ts';

	let { children } = $props();

	initSession();
</script>

{@render children()}
<RecoveryCodeDialog />
