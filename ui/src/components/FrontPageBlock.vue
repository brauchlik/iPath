<script setup lang="ts">
import { useFrontPage } from '../content/useFrontPage';
import MarkdownView from './MarkdownView.vue';

const { front } = useFrontPage();
</script>

<template>
  <section v-if="front" class="front-block" aria-labelledby="front-block-title" data-testid="front-block">
    <h2 id="front-block-title" class="sechead" data-testid="front-block-title">{{ front.title }}</h2>
    <MarkdownView class="intro" :source="front.body" :heading-offset="2" data-testid="front-block-text" />
  </section>
</template>
