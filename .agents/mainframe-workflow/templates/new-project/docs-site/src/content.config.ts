import { readFileSync } from 'node:fs';
import { defineCollection } from 'astro:content';
import { glob } from 'astro/loaders';
import { docsSchema } from '@astrojs/starlight/schema';

// docs/ (repo root) is the source of truth and stays plain GitHub markdown: no frontmatter, one `# H1` per
// page. Starlight's schema requires a `title`, so we wrap the glob loader and inject the first H1 as the title
// before validation. `base` resolves against docs-site/ (Astro's config root).
const repoDocs = glob({ pattern: '**/*.md', base: '../docs' });

function titleFromH1(filePath: string | undefined): string | undefined {
	if (!filePath) return undefined;
	const match = readFileSync(filePath, 'utf-8').match(/^#[ \t]+(.+?)[ \t#]*$/m);
	return match?.[1];
}

export const collections = {
	docs: defineCollection({
		loader: {
			name: 'repo-docs-loader',
			load: async (context) => {
				// The glob loader logs a page that fails to render (e.g. a broken link, see
				// plugins/remark-docs-links.mjs) and carries on; collect those so a build fails instead.
				const errors: string[] = [];
				const logger = Object.create(context.logger, {
					error: { value: (msg: string) => (errors.push(msg), context.logger.error(msg)) },
				});
				await repoDocs.load({
					...context,
					logger,
					parseData: (props) =>
						context.parseData(
							props.data.title
								? props
								: { ...props, data: { ...props.data, title: titleFromH1(props.filePath) } },
						),
				});
				// No watcher means `astro build`; in dev the error is logged and the server keeps running.
				if (errors.length && !context.watcher) throw new Error(`${errors.length} docs page(s) failed to render`);
			},
		},
		schema: docsSchema(),
	}),
};
