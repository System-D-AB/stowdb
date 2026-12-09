// The two things the examples use from Node beyond the web platform's own API (fetch, crypto). Declared here so the
// examples need no package of type declarations.
declare const process: {
  env: Record<string, string | undefined>;
  exitCode?: number;
};
