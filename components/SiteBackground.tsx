import Image from "next/image";

/** One stationary realm behind the site; foreground content scrolls over it. */
export function SiteBackground() {
  return (
    <div className="site-background" aria-hidden="true">
      <Image src="/asgard-realm.webp" alt="" fill sizes="100vw" priority />
    </div>
  );
}
