// How the app's icons are compacted at each build (see CompactSvgs in Lyrious.UILib.csproj).
// The app reads only the icons' path data (AppIcons.Load), parsed by Avalonia: numbers keep their
// leading zero and a space before a minus, so every number stands on its own.
module.exports = {
	multipass: true,
	plugins: [
		{
			name: 'preset-default',
			params: {
				overrides: {
					convertPathData: {
						leadingZero: false,
						negativeExtraSpace: false,
						noSpaceAfterFlags: false,
					},
				},
			},
		},
	],
};
