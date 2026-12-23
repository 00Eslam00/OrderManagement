import { Check, Copy } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import { Tooltip } from "@/components/ui/tooltip";
import { cn, shortId } from "@/lib/utils";

export function CopyButton({ value, label = "Copy", className }: { value: string; label?: string; className?: string }) {
  const [copied, setCopied] = useState(false);
  return (
    <Tooltip content={copied ? "Copied" : label}>
      <button
        type="button"
        aria-label={label}
        className={cn(
          "inline-flex size-6 items-center justify-center rounded-md text-subtle-foreground transition-colors hover:bg-surface-sunken hover:text-foreground",
          className,
        )}
        onClick={(event) => {
          event.stopPropagation();
          void navigator.clipboard.writeText(value).then(
            () => {
              setCopied(true);
              setTimeout(() => setCopied(false), 1500);
            },
            () => toast.error("Couldn't copy to the clipboard."),
          );
        }}
      >
        {copied ? <Check className="size-3.5 text-success-soft-foreground" /> : <Copy className="size-3.5" />}
      </button>
    </Tooltip>
  );
}

/** A GUID shown short, monospaced, with the full value one click away. */
export function IdText({ id, full, className, copy = true }: { id: string; full?: boolean; className?: string; copy?: boolean }) {
  return (
    <span className={cn("inline-flex items-center gap-1", className)}>
      <span className="font-mono text-[12.5px] tracking-tight" title={id}>
        {full ? id : shortId(id)}
      </span>
      {copy && <CopyButton value={id} label="Copy ID" />}
    </span>
  );
}
