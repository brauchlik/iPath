<script setup lang="ts">
import LandingView from '../components/LandingView.vue';
import SignedInHome from '../components/SignedInHome.vue';
import { useSession } from '../session/useSession';

const { me } = useSession();
</script>

<template>
  <SignedInHome v-if="me" />
  <LandingView v-else />
</template>
