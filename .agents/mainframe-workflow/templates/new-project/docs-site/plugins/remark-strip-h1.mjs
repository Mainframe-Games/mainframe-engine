// Drops a page's leading `# H1`. docs/ pages keep their H1 so they read well on GitHub, but Starlight already
// renders the title (injected from that same H1 in src/content.config.ts), so without this it shows twice.
export default function remarkStripH1() {
	return (tree) => {
		const first = tree.children.findIndex((node) => node.type === 'heading');
		if (first !== -1 && tree.children[first].depth === 1) tree.children.splice(first, 1);
	};
}
