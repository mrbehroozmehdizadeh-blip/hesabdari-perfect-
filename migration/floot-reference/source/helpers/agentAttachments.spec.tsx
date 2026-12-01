import {ownerAttachmentPrincipal,attachmentPrefixFor,ATTACHMENT_LIMITS} from "./agentAttachments";

describe("owner attachment isolation",()=>{
 it("derives a distinct storage namespace for each authenticated user",()=>{
  const first=ownerAttachmentPrincipal(17),second=ownerAttachmentPrincipal(18);
  expect(first.kind).toBe("owner");
  expect(first.key).toBe("17");
  expect(attachmentPrefixFor(first)).not.toBe(attachmentPrefixFor(second));
 });
 it("keeps server-side attachment limits aligned with the chat UI",()=>{
  expect(ATTACHMENT_LIMITS.maxPerMessage).toBe(3);
  expect(ATTACHMENT_LIMITS.maxBytes).toBe(10*1024*1024);
  expect(ATTACHMENT_LIMITS.contentTypes).toContain("application/pdf");
 });
});
